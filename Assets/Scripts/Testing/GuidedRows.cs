#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace IT.Testing
{
    // TS.2 (guided rows; R0 ruled 2026-12-16): the scenario's rows ON SCREEN, one at a time, with
    // result keys that write the outcome log. Lives on the DDOL [ScenarioRunner] host (built once
    // per Play, survives Boot / Title / Continue) and is created ONLY when a scenario is active.
    //
    // KEYS (OQ-2 (c), OQ-3 (b)): F10 or ']' = pass · F11 or '[' = fail · F12 or '\' = skip, each
    // writes one "row" line and advances · Backspace = undo (OQ-4 (b)): steps back one row and
    // writes a "rowUndo" line; the reader takes the LAST result per row. Nothing else in the game
    // reads these keys, so they stay live under pause, GAME OVER and every prompt.
    //
    // PASS/FAIL stays the owner's call: tagHits only says whether lines carrying the row's
    // expectTags appeared during the row (evidence presence, not a verdict).
    //
    // OVERLAY (OQ-5 ruled: always on, READABLE): its own canvas, ScaleWithScreenSize against
    // 1920x1080, row text 40 px + hint 28 px on a dark panel, top-left. No raycast targets and no
    // EventSystem: it can never take input from the game.
    sealed class GuidedRows : MonoBehaviour
    {
        enum Mode { SettingUp, Running, Done, Stopped }

        List<ScenarioRow> _rows;
        string _scenarioId;
        int _index;
        int _rowStartFrame;
        Mode _mode = Mode.SettingUp;
        readonly Stack<int> _history = new();
        readonly Dictionary<string, string> _lastResult = new();
        readonly Dictionary<string, int> _tagHits = new();

        Text _rowText;
        Text _hintText;

        const string Hint = "F10 / ]  pass     F11 / [  fail     F12 / \\  skip     Backspace  undo";

        internal void Init(ScenarioFile s, string startRowId)
        {
            _rows = s.rows ?? new List<ScenarioRow>();
            _scenarioId = s.meta.id;
            _index = 0;
            if (!string.IsNullOrEmpty(startRowId))
            {
                int found = _rows.FindIndex(r => r != null && r.id == startRowId);
                if (found >= 0) _index = found;
                else Debug.LogWarning($"[Scenario] start row '{startRowId}' not found in '{_scenarioId}' — starting at row 1");
            }
            BuildOverlay();
            Render();
            OutcomeLog.LineCaptured += OnLineCaptured;
        }

        void OnDestroy() => OutcomeLog.LineCaptured -= OnLineCaptured;

        // Called at "setup complete" (ScenarioRunner.InScene).
        internal void BeginRows()
        {
            if (_mode != Mode.SettingUp) return;
            if (_rows.Count == 0) { _mode = Mode.Done; Render(); return; }
            _mode = Mode.Running;
            StartRow();
        }

        internal void ShowStopped(string fixture)
        {
            _mode = Mode.Stopped;
            if (_rowText == null) return;
            _rowText.text = $"Scenario '{_scenarioId}' STOPPED at fixture '{fixture}' — rows not started.";
            _hintText.text = "Read the fail prompt; its OK exits Play.";
        }

        void StartRow()
        {
            _rowStartFrame = Time.frameCount;
            _tagHits.Clear();
            Render();
        }

        void OnLineCaptured(string text)
        {
            if (_mode != Mode.Running || _index >= _rows.Count || string.IsNullOrEmpty(text)) return;
            var tags = _rows[_index].expectTags;
            if (tags == null) return;
            foreach (var tag in tags)
                if (!string.IsNullOrEmpty(tag) && text.Contains(tag))
                    _tagHits[tag] = (_tagHits.TryGetValue(tag, out var n) ? n : 0) + 1;
        }

        void Update()
        {
            if (_mode != Mode.Running && _mode != Mode.Done) return;
            var kb = Keyboard.current;
            if (kb == null) return;

            if (kb.backspaceKey.wasPressedThisFrame) { Undo(); return; }
            if (_mode != Mode.Running) return;   // after the last row, result keys write nothing (S-6)

            if (kb.f10Key.wasPressedThisFrame || kb.rightBracketKey.wasPressedThisFrame) Record("pass");
            else if (kb.f11Key.wasPressedThisFrame || kb.leftBracketKey.wasPressedThisFrame) Record("fail");
            else if (kb.f12Key.wasPressedThisFrame || kb.backslashKey.wasPressedThisFrame) Record("skip");
        }

        void Record(string result)
        {
            var row = _rows[_index];
            var hits = new Dictionary<string, int>();
            if (row.expectTags != null)
                foreach (var tag in row.expectTags)
                    if (!string.IsNullOrEmpty(tag))
                        hits[tag] = _tagHits.TryGetValue(tag, out var n) ? n : 0;
            OutcomeLog.Row(row.id, result, _rowStartFrame, Time.frameCount, hits);
            _lastResult[row.id] = result;
            Debug.Log($"[Scenario] row {row.id}: {result}");
            _history.Push(_index);
            _index++;
            if (_index < _rows.Count) { StartRow(); return; }
            _mode = Mode.Done;
            WriteSummary();
            Render();
        }

        void Undo()
        {
            if (_history.Count == 0) return;   // nothing recorded yet (S-6)
            int back = _history.Pop();
            var id = _rows[back].id;
            OutcomeLog.RowUndo(id);
            _lastResult.Remove(id);
            Debug.Log($"[Scenario] row {id}: undone — record it again");
            _index = back;
            _mode = Mode.Running;
            StartRow();
        }

        void WriteSummary()
        {
            int p = 0, f = 0, s = 0;
            foreach (var r in _lastResult.Values)
            {
                if (r == "pass") p++;
                else if (r == "fail") f++;
                else s++;
            }
            OutcomeLog.RowsSummary(p, f, s, _rows.Count);
            Debug.Log($"[Scenario] rows done — {p} pass, {f} fail, {s} skip ({_rows.Count} rows)");
        }

        void Render()
        {
            if (_rowText == null) return;
            switch (_mode)
            {
                case Mode.SettingUp:
                    _rowText.text = $"Scenario '{_scenarioId}': setting up — {_rows.Count} row(s) start at setup complete.";
                    _hintText.text = "";
                    break;
                case Mode.Running:
                    var row = _rows[_index];
                    _rowText.text = $"{row.id}  ({_index + 1}/{_rows.Count})\n{row.text}";
                    _hintText.text = Hint;
                    break;
                case Mode.Done:
                    int p = 0, f = 0, s = 0;
                    foreach (var r in _lastResult.Values) { if (r == "pass") p++; else if (r == "fail") f++; else s++; }
                    _rowText.text = $"Rows done — {p} pass, {f} fail, {s} skip ({_rows.Count} rows). Free play.";
                    _hintText.text = "Backspace  undo the last row";
                    break;
            }
        }

        void BuildOverlay()
        {
            var canvasGo = new GameObject("[GuidedRows] Canvas", typeof(RectTransform));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 1000;   // above PresentationRoot's screen canvas (S-3)
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            // No GraphicRaycaster and no EventSystem: the overlay never takes input.

            var panelGo = new GameObject("Panel", typeof(RectTransform), typeof(Image),
                typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            panelGo.transform.SetParent(canvasGo.transform, false);
            var panel = (RectTransform)panelGo.transform;
            // Clean-up rung (TS.2 open item, owner-ruled 2026-12-19): BOTTOM-LEFT and 520 wide, so it
            // clears the centred prompt window (left edge ≈ x 609 in these 1920×1080 units at 16:9;
            // 24 + 520 + 48 padding = 592) and the top-left HUD. A Game view narrower than 16:9
            // moves the window's edge in, and a long row may touch it again (named limit).
            panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(0f, 0f);
            panel.anchoredPosition = new Vector2(24f, 24f);
            var bg = panelGo.GetComponent<Image>();
            bg.color = new Color(0f, 0f, 0f, 0.78f);
            bg.raycastTarget = false;
            var layout = panelGo.GetComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(24, 24, 16, 16);
            layout.spacing = 10f;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = layout.childForceExpandHeight = false;
            var fitter = panelGo.GetComponent<ContentSizeFitter>();
            fitter.horizontalFit = fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            _rowText = BuildText(panel, "Row", 32, FontStyle.Bold, 520f);     // was 40 / 1100 (owner confirms 32 readable: row CU-TS2a)
            _hintText = BuildText(panel, "Hint", 24, FontStyle.Normal, 520f); // was 28 / 1100
        }

        static Text BuildText(Transform parent, string name, int size, FontStyle style, float width)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            var text = go.GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = size;
            text.fontStyle = style;
            text.color = Color.white;
            text.raycastTarget = false;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            go.GetComponent<LayoutElement>().preferredWidth = width;
            return text;
        }
    }
}
#endif
