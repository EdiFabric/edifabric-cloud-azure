namespace EdiFabric.Api.DotNet
{
    /// <summary>
    /// Licenses ediFabric .NET for the process with License.EnsureToken, on every plan. Developer, Enterprise and Perpetual get a token,
    /// cached on disk and refreshed before it expires, so the operations are checked locally. Community and the demo serial are checked
    /// online on each operation. Enterprise and Perpetual hosts with an offline token call License.SetToken instead (see UseToken).
    /// </summary>
    public static class EdiLicense
    {
        /// <summary>EnsureToken gets a new token when the cached one expires within this many seconds.</summary>
        private const int TokenSeconds = 3600;

        private static readonly object Lock = new();
        private static string? _serial;
        private static bool _licensed;

        /// <summary>Licenses the process with the serial. A failure is logged, not thrown: the first operation tries again.</summary>
        public static void Init(string serial)
        {
            if (string.IsNullOrWhiteSpace(serial))
                throw new InvalidOperationException("No ApiKey configuration: set it to your serial.");

            _serial = serial.Trim();
            try
            {
                Ensure();
            }
            catch (LicenseException ex)
            {
                Console.WriteLine($"ediFabric .NET isn't licensed yet ({ex.ErrorCode}): {ex.Message}");
            }
        }

        /// <summary>
        /// Enterprise and Perpetual: applies an offline token you store yourself, such as a long-lived token, instead of the serial.
        /// No license call is made after it.
        /// </summary>
        public static void UseToken(string token)
        {
            lock (Lock)
            {
                License.SetToken(token);
                _licensed = true;
            }
        }

        /// <summary>Called before each operation. Once EnsureToken succeeds, ediFabric .NET refreshes the token itself.</summary>
        internal static void Ensure()
        {
            if (Volatile.Read(ref _licensed))
                return;

            lock (Lock)
            {
                if (_licensed)
                    return;

                if (string.IsNullOrEmpty(_serial))
                    throw new InvalidOperationException("ediFabric .NET isn't licensed: call EdiLicense.Init with your serial.");

                License.EnsureToken(_serial, TokenSeconds);
                Volatile.Write(ref _licensed, true);
            }
        }
    }
}
