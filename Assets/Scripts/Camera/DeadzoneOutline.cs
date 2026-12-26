using UnityEngine;
using IT.Boot;

namespace IT.CameraSystem
{
    /// <summary>
    /// Editor-only deadzone outline (owner-authorized 2026-12-25, built 2026-12-26). Put on a scene's camera
    /// (the CAM6Test generator adds it). With the Game view's Gizmos button on, it draws the current camera
    /// mode's follow box: the dead zone in Deadzone follow, a centre point in Always follow, nothing in Fixed,
    /// Slide or Slide-hold. It reads <see cref="CameraController.TryGetFollowBox"/>; it never moves anything.
    /// Gizmos do not run in a build, so a build draws nothing.
    /// </summary>
    public sealed class DeadzoneOutline : MonoBehaviour
    {
        [SerializeField] Color _color = new Color(1f, 0.9f, 0.1f, 1f);
        [Tooltip("Radius of the centre mark drawn for Always follow, in world units.")]
        [SerializeField] float _pointRadius = 0.12f;

#if UNITY_EDITOR
        void OnDrawGizmos()
        {
            if (!Application.isPlaying) return;
            var cc = SystemsRoot.Instance != null ? SystemsRoot.Instance.CameraController : null;
            if (cc == null || !cc.TryGetFollowBox(out var box)) return;
            Gizmos.color = _color;
            Vector3 c = new Vector3(box.center.x, box.center.y, 0f);
            if (box.width <= 0f && box.height <= 0f)
            {
                Gizmos.DrawLine(c + new Vector3(-_pointRadius, 0f), c + new Vector3(_pointRadius, 0f));
                Gizmos.DrawLine(c + new Vector3(0f, -_pointRadius), c + new Vector3(0f, _pointRadius));
                return;
            }
            Gizmos.DrawWireCube(c, new Vector3(box.width, box.height, 0f));
        }
#endif
    }
}
