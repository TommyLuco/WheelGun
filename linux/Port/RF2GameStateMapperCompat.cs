namespace CrewChiefV4.rFactor2
{
    /// <summary>
    /// The shared memory reader resets RF2GameStateMapper's plugin-verification flag when it
    /// disconnects. Upstream's mapper (3.6k lines, game-state and audio bound) is not ported
    /// yet, so this carries the flag until it is.
    /// </summary>
    public static class RF2GameStateMapper
    {
        public static bool pluginVerified = false;
    }
}
