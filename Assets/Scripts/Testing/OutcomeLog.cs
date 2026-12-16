#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace IT.Testing
{
    // TS.1 R5 (DD10 + OQ-3(b), owner-ruled 2026-12-14): the per-SITTING outcome log.
    // One dated JSON-lines file per Play press under <project>/TestScenarios/Logs/ — never
    // Editor.log or anything Unity rotates (the 12-13 restart overwrote 12-07..12-13 evidence).
    // Never overwritten (a name collision gets -2, -3, ...). Write-through: AutoFlush per line,
    // so a stopped Play keeps everything written so far. Captures tagged "[...]" lines plus
    // every warning/error, on the MAIN-thread callback (H-10). Any IO failure disables the
    // log once, loudly, and never throws into gameplay.
    static class OutcomeLog
    {
        static StreamWriter _writer;
        static bool _writing;   // re-entrancy guard (our own warning must not recurse)
        public static string FilePath { get; private set; }

        public static void Open(string logsDir, string scenarioId)
        {
            try
            {
                Directory.CreateDirectory(logsDir);
                var stem = $"{DateTime.Now:yyyy-MM-dd_HHmmss}_{Sanitize(scenarioId)}";
                var path = Path.Combine(logsDir, stem + ".jsonl");
                for (int n = 2; File.Exists(path); n++) path = Path.Combine(logsDir, $"{stem}-{n}.jsonl");
                _writer = new StreamWriter(path, false, new UTF8Encoding(false)) { AutoFlush = true };
                FilePath = path;
                Application.logMessageReceived += OnLog;
                Application.quitting += Close;
            }
            catch (Exception e)
            {
                _writer = null;
                Debug.LogWarning($"[Scenario] outcome log could not be opened — {e.GetType().Name}: {e.Message}");
            }
        }

        public static void Header(ScenarioFile s, string projectRoot, string sandbox)
        {
            var sb = new StringBuilder("{\"kind\":\"header\"");
            Field(sb, "scenarioId", s.meta.id);
            Field(sb, "intent", s.meta.intent);
            Field(sb, "time", DateTime.Now.ToString("o"));
            Field(sb, "unity", Application.unityVersion);
            Field(sb, "bootPath", s.meta.bootPath);
            Field(sb, "startScene", s.meta.startScene);
            Field(sb, "gitHead", GitHead(projectRoot));
            Field(sb, "sandbox", sandbox);
            sb.Append(",\"rows\":[");
            for (int i = 0; i < s.rows.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("{\"id\":\"").Append(Esc(s.rows[i].id)).Append("\",\"text\":\"").Append(Esc(s.rows[i].text)).Append("\"}");
            }
            sb.Append("]}");
            Write(sb.ToString());
        }

        public static void Assert(string name, bool pass, string detail)
        {
            var sb = new StringBuilder("{\"kind\":\"assert\"");
            Field(sb, "name", name);
            sb.Append(",\"pass\":").Append(pass ? "true" : "false");
            Field(sb, "detail", detail);
            Stamp(sb);
            Write(sb.Append('}').ToString());
        }

        public static void Event(string text)
        {
            var sb = new StringBuilder("{\"kind\":\"event\"");
            Field(sb, "text", text);
            Stamp(sb);
            Write(sb.Append('}').ToString());
        }

        // TS.2: one result line per row key press (DD3). tagHits = how many captured lines in the
        // row's window carried each expectTag: evidence presence, not a verdict.
        public static void Row(string id, string result, int startFrame, int endFrame,
                               System.Collections.Generic.Dictionary<string, int> tagHits)
        {
            var sb = new StringBuilder("{\"kind\":\"row\"");
            Field(sb, "id", id);
            Field(sb, "result", result);
            sb.Append(",\"startedFrame\":").Append(startFrame).Append(",\"endedFrame\":").Append(endFrame);
            sb.Append(",\"tagHits\":{");
            bool first = true;
            foreach (var kv in tagHits)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append('"').Append(Esc(kv.Key)).Append("\":").Append(kv.Value);
            }
            sb.Append('}');
            Stamp(sb);
            Write(sb.Append('}').ToString());
        }

        // TS.2 (OQ-4 (b) ruled): an undo appends; the reader takes the LAST result per row.
        public static void RowUndo(string id)
        {
            var sb = new StringBuilder("{\"kind\":\"rowUndo\"");
            Field(sb, "id", id);
            Stamp(sb);
            Write(sb.Append('}').ToString());
        }

        public static void RowsSummary(int pass, int fail, int skip, int rows)
        {
            var sb = new StringBuilder("{\"kind\":\"rowsSummary\"");
            sb.Append(",\"pass\":").Append(pass).Append(",\"fail\":").Append(fail)
              .Append(",\"skip\":").Append(skip).Append(",\"rows\":").Append(rows);
            Stamp(sb);
            Write(sb.Append('}').ToString());
        }

        // TS.2: every line the log captures is also offered to the guided-rows tag counter.
        public static event Action<string> LineCaptured;

        static void OnLog(string condition, string stackTrace, LogType type)
        {
            if (_writing || _writer == null) return;
            bool tagged = condition != null && condition.StartsWith("[");
            if (!tagged && type == LogType.Log) return;
            LineCaptured?.Invoke(condition);
            var sb = new StringBuilder("{\"kind\":\"log\"");
            Field(sb, "type", type.ToString());
            Field(sb, "text", condition);
            Stamp(sb);
            Write(sb.Append('}').ToString());
        }

        static void Stamp(StringBuilder sb)
            => sb.Append(",\"frame\":").Append(Time.frameCount)
                 .Append(",\"t\":").Append(Time.unscaledTime.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));

        static void Write(string line)
        {
            if (_writer == null) return;
            _writing = true;
            try { _writer.WriteLine(line); }
            catch (Exception e)
            {
                Close();
                Debug.LogWarning($"[Scenario] outcome log disabled after an IO error — {e.GetType().Name}: {e.Message}");
            }
            finally { _writing = false; }
        }

        static void Close()
        {
            Application.logMessageReceived -= OnLog;
            Application.quitting -= Close;
            try { _writer?.Dispose(); } catch { /* closing only */ }
            _writer = null;
        }

        // Unity repo HEAD, read from .git without a git process (Editor only; else "unknown").
        static string GitHead(string projectRoot)
        {
            try
            {
                var git = Path.Combine(projectRoot, ".git");
                var head = File.ReadAllText(Path.Combine(git, "HEAD")).Trim();
                if (!head.StartsWith("ref: ")) return head;
                var refName = head.Substring(5);
                var refFile = Path.Combine(git, refName);
                if (File.Exists(refFile)) return File.ReadAllText(refFile).Trim();
                var packed = Path.Combine(git, "packed-refs");
                if (File.Exists(packed))
                    foreach (var line in File.ReadAllLines(packed))
                        if (line.EndsWith(" " + refName)) return line.Substring(0, line.IndexOf(' '));
            }
            catch { /* fall through */ }
            return "unknown";
        }

        static void Field(StringBuilder sb, string key, string value)
            => sb.Append(",\"").Append(key).Append("\":\"").Append(Esc(value)).Append('"');

        static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        static string Sanitize(string id)
        {
            if (string.IsNullOrEmpty(id)) return "scenario";
            var sb = new StringBuilder();
            foreach (var c in id) sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '-');
            return sb.ToString();
        }
    }
}
#endif
