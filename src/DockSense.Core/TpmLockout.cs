using System.Buffers.Binary;

namespace DockSense.Core;

/// <summary>
/// What a TPM 2.0 says about its protection against guessing: the counter behind Windows' "This sign-in option is
/// disabled because of failed sign-in attempts or repeated shutdowns". The TPM counts a wrong PIN, and also a
/// power loss without a proper shutdown after a PIN was used. For the diagnostic report only: DockSense reads it
/// and never writes to the TPM.
/// </summary>
/// <param name="FailedTries">Failures counted at the moment (TPM_PT_LOCKOUT_COUNTER).</param>
/// <param name="MaxTries">The count at which the TPM locks (TPM_PT_MAX_AUTH_FAIL).</param>
/// <param name="RecoverySeconds">Powered-on time after which one failure is forgiven (TPM_PT_LOCKOUT_INTERVAL).</param>
/// <param name="InLockout">Whether the TPM refuses protected keys right now, when it told.</param>
public sealed record TpmLockout(uint FailedTries, uint MaxTries, uint RecoverySeconds, bool? InLockout)
{
    private const uint PermanentProperty = 0x200;
    private const uint LockoutCounterProperty = 0x20E;
    private const uint MaxAuthFailProperty = 0x20F;
    private const uint LockoutIntervalProperty = 0x210;
    private const uint InLockoutBit = 1 << 9;
    private const int HeaderLength = 10;

    /// <summary>
    /// TPM2_GetCapability for the variable properties from TPM_PT_PERMANENT up to the lockout ones: a read that
    /// needs no authorization and changes nothing.
    /// </summary>
    public static byte[] Query =>
    [
        0x80, 0x01,             // TPM_ST_NO_SESSIONS
        0x00, 0x00, 0x00, 0x16, // 22 bytes
        0x00, 0x00, 0x01, 0x7A, // TPM_CC_GetCapability
        0x00, 0x00, 0x00, 0x06, // TPM_CAP_TPM_PROPERTIES
        0x00, 0x00, 0x02, 0x00, // from TPM_PT_PERMANENT
        0x00, 0x00, 0x00, 0x12, // 18 properties: up to TPM_PT_LOCKOUT_RECOVERY
    ];

    /// <summary>Reads the TPM's answer to <see cref="Query"/>. Null with a reason when it is not one.</summary>
    public static TpmLockout? Parse(ReadOnlySpan<byte> response, out string why)
    {
        why = string.Empty;
        if (response.Length < HeaderLength)
        {
            why = "the answer is too short";
            return null;
        }

        var code = BinaryPrimitives.ReadUInt32BigEndian(response[6..]);
        if (code != 0)
        {
            why = $"the TPM answered 0x{code:X}";
            return null;
        }

        // After the header: more data (1 byte), the capability (4), the number of properties (4), then pairs of
        // property and value (4 + 4 each).
        const int pairs = HeaderLength + 9;
        if (response.Length < pairs)
        {
            why = "the answer is too short";
            return null;
        }

        var count = BinaryPrimitives.ReadUInt32BigEndian(response[(HeaderLength + 5)..]);
        uint? permanent = null, failed = null, max = null, interval = null;
        for (var i = 0; i < count && pairs + (i * 8) + 8 <= response.Length; i++)
        {
            var entry = response[(pairs + (i * 8))..];
            var value = BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
            switch (BinaryPrimitives.ReadUInt32BigEndian(entry))
            {
                case PermanentProperty:
                    permanent = value;
                    break;
                case LockoutCounterProperty:
                    failed = value;
                    break;
                case MaxAuthFailProperty:
                    max = value;
                    break;
                case LockoutIntervalProperty:
                    interval = value;
                    break;
            }
        }

        if (failed is null || max is null)
        {
            why = "the answer lacks the lockout counter";
            return null;
        }

        return new TpmLockout(failed.Value, max.Value, interval ?? 0, permanent is { } flags ? (flags & InLockoutBit) != 0 : null);
    }

    public override string ToString()
    {
        var state = InLockout switch { true => "LOCKED OUT", false => "not locked out", null => "lockout state not told" };
        var recovery = RecoverySeconds == 0 ? string.Empty : $"; one is forgiven every {RecoverySeconds} s of powered-on time";
        return $"{FailedTries} of {MaxTries} failed tries counted, {state}{recovery}";
    }
}
