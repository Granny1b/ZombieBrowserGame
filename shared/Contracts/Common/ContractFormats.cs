namespace Game.Contracts.Common
{
    /// <summary>
    /// Wire-format conventions for values that the JSON serializers on each side do not agree on.
    /// </summary>
    public static class ContractFormats
    {
        /// <summary>
        /// Timestamps are sent as strings, never as <c>System.DateTime</c> fields: Unity's JsonUtility
        /// cannot serialize DateTime at all (the field is silently dropped), and System.Text.Json and
        /// Newtonsoft format/parse DateTime kinds and offsets differently.
        /// <para>
        /// Format: ISO-8601 round-trip ("o") in UTC, e.g. <c>2026-12-13T10:15:30.1234567Z</c>.
        /// Write: <c>DateTime.UtcNow.ToString(ContractFormats.DateTimeUtc, CultureInfo.InvariantCulture)</c>.
        /// Read: <c>DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)</c>.
        /// </para>
        /// </summary>
        public const string DateTimeUtc = "o";
    }
}
