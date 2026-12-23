namespace WarzoneHelper.Game
{
    /// <summary>
    /// Event names only the Warzone profile emits (screen CV, roster, chat/killfeed). Core's generic
    /// names stay in <see cref="GameHelper.Core.Events.EventNames"/>. The strings are what the
    /// Overwolf app and the console host receive, so keep them stable.
    /// </summary>
    public static class WarzoneEventNames
    {
        // --- Screen / CV derived ---
        public const string Deployed = "DEPLOYED";
        public const string GameStateChanged = "GAME_STATE_CHANGED";
        public const string HealthChanged = "HEALTH_CHANGED";
        public const string PlayerDead = "PLAYER_DEAD";
        public const string LobbyIdChanged = "LOBBY_ID_CHANGED";
        public const string ChatMessage = "CHAT_MESSAGE";
        public const string PartyListChanged = "PARTY_LIST_CHANGED";
        public const string MatchListChanged = "MATCH_LIST_CHANGED";
        public const string SpectatingPlayer = "SPECTATING_PLAYER";
        public const string PerfStats = "PERF_STATS";
        #region PartyCode (disabled: party codes no longer exist in the game; uncomment to re-enable)
        // public const string PartyCodeChanged = "PARTY_CODE_CHANGED";
        #endregion
        public const string GameVersionChanged = "GAME_VERSION_CHANGED"; // on-screen build/version watermark changed
        public const string PlayerInspected = "PLAYER_INSPECTED";

        // --- Unified player roster (built from party/match/squad/chat/killfeed sources) ---
        public const string PlayerJoined = "PLAYER_JOINED";
        public const string PlayerLeft = "PLAYER_LEFT";       // left/removed (rare; usually marked disconnected instead)
        public const string PlayerChanged = "PLAYER_CHANGED"; // any tracked attribute changed
        public const string KillfeedEntry = "KILLFEED_ENTRY"; // "<killer> killed <victim>"
    }
}
