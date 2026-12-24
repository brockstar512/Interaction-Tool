namespace IT.Core.Config
{
    /// <summary>
    /// Multiplayer rules MP-1 (owner-ruled 2026-12-24): game-settings.json "multiplayerPriority".
    /// Shared (default): the camera frames everyone's midpoint; a player who steps too far is stopped.
    /// Player1: the camera follows the leader; others keep up (Story 7.5; until then it runs as Shared).
    /// </summary>
    public enum MultiplayerPriority
    {
        Shared = 0,
        Player1 = 1,
    }
}
