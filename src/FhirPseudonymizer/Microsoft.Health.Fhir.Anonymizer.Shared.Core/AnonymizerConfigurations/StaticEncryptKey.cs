using System.Text;

namespace Microsoft.Health.Fhir.Anonymizer.Core.AnonymizerConfigurations
{
    /// <summary>
    ///     Turns an encryptKey that's used as the AES-256 key as-is - i.e. without a key
    ///     derivation context - into the 32 bytes of that key. Three forms are accepted, told
    ///     apart by length alone, so none of them can be mistaken for another:
    ///     <list type="bullet">
    ///         <item>
    ///             64 hex characters, decoded, e.g. from <c>openssl rand -hex 32</c>.
    ///         </item>
    ///         <item>
    ///             44 base64 characters, decoded, e.g. from <c>openssl rand -base64 32</c>.
    ///         </item>
    ///         <item>
    ///             Exactly 32 bytes as UTF-8, whose bytes are the key. The original form, kept so
    ///             that existing keys keep decrypting what they encrypted. Since such a key is made
    ///             of printable characters, it can't carry the full 256 bits of entropy an AES-256
    ///             key is meant to have: one from <c>openssl rand -base64 24</c> has 192.
    ///         </item>
    ///     </list>
    ///     The encoded forms used to be rejected for not being 32 bytes long, so accepting them
    ///     changes the meaning of no key that worked before.
    /// </summary>
    public static class StaticEncryptKey
    {
        public const int KeyLengthInBytes = 32;

        public const int HexLength = KeyLengthInBytes * 2;

        // with one "=" of padding
        public const int Base64Length = (KeyLengthInBytes + 2) / 3 * 4;

        public static bool TryDecode(string encryptKey, out byte[] key)
        {
            key = null;
            if (string.IsNullOrEmpty(encryptKey))
            {
                return false;
            }

            if (encryptKey.Length == HexLength)
            {
                if (!encryptKey.All(char.IsAsciiHexDigit))
                {
                    return false;
                }

                key = Convert.FromHexString(encryptKey);
                return true;
            }

            if (encryptKey.Length == Base64Length)
            {
                var decoded = new byte[KeyLengthInBytes];
                if (
                    !Convert.TryFromBase64String(encryptKey, decoded, out var bytesWritten)
                    || bytesWritten != KeyLengthInBytes
                )
                {
                    return false;
                }

                key = decoded;
                return true;
            }

            // Neither of the lengths above can be 32 bytes as UTF-8, which is at least one byte
            // per character.
            if (Encoding.UTF8.GetByteCount(encryptKey) == KeyLengthInBytes)
            {
                key = Encoding.UTF8.GetBytes(encryptKey);
                return true;
            }

            return false;
        }

        /// <summary>
        ///     Like <see cref="TryDecode" />, but throws if <paramref name="encryptKey" /> is in
        ///     none of the accepted forms. The message never includes the key itself: it ends up in
        ///     logs and, for configs sent along with a request, in the response.
        /// </summary>
        public static byte[] Decode(string encryptKey)
        {
            if (TryDecode(encryptKey, out var key))
            {
                return key;
            }

            throw new AnonymizerConfigurationErrorsException(
                $"The configured encryptKey is {encryptKey?.Length ?? 0} characters "
                    + $"({Encoding.UTF8.GetByteCount(encryptKey ?? string.Empty)} bytes as UTF-8) long, "
                    + "but is used as the AES-256 key as-is, so it must be either "
                    + $"{HexLength} hex characters, e.g. from `openssl rand -hex 32`, "
                    + $"{Base64Length} base64 characters, e.g. from `openssl rand -base64 32`, or, "
                    + $"for existing keys, exactly {KeyLengthInBytes} bytes as UTF-8. "
                    + "Alternatively, set a key derivation context to derive the AES key from it."
            );
        }
    }
}
