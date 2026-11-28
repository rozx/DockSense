using DockSense.Core;

namespace DockSense.Core.Tests;

public sealed class TpmLockoutTests
{
    /// <summary>A TPM2_GetCapability answer with the given properties, as a TPM sends it (big-endian).</summary>
    private static byte[] Answer(uint responseCode, params (uint Property, uint Value)[] properties)
    {
        List<byte> bytes = [0x80, 0x01];
        void Add(uint value) => bytes.AddRange([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);

        Add((uint)(10 + 9 + (properties.Length * 8)));
        Add(responseCode);
        bytes.Add(0); // no more data
        Add(6);       // TPM_CAP_TPM_PROPERTIES
        Add((uint)properties.Length);
        foreach (var (property, value) in properties)
        {
            Add(property);
            Add(value);
        }

        return [.. bytes];
    }

    [Fact]
    public void The_query_is_a_get_capability_command_of_the_length_it_states()
    {
        var query = TpmLockout.Query;

        Assert.Equal(22, query.Length);
        Assert.Equal(query.Length, (query[2] << 24) | (query[3] << 16) | (query[4] << 8) | query[5]);
        Assert.Equal([0x00, 0x00, 0x01, 0x7A], query[6..10]);
    }

    [Fact]
    public void Reads_the_counter_its_limit_the_recovery_time_and_the_lockout_flag()
    {
        var answer = Answer(
            0,
            (0x200, 0x0000_0405), // lockoutAuthSet, tpmGeneratedEPS, owner auth set; not in lockout
            (0x201, 0x8000_000F),
            (0x20E, 7),
            (0x20F, 32),
            (0x210, 7200),
            (0x211, 86400));

        var lockout = TpmLockout.Parse(answer, out _);

        Assert.Equal(new TpmLockout(7, 32, 7200, InLockout: false), lockout);
        Assert.Equal("7 of 32 failed tries counted, not locked out; one is forgiven every 7200 s of powered-on time", lockout!.ToString());
    }

    [Fact]
    public void Tells_a_tpm_that_is_locked_out()
    {
        var answer = Answer(0, (0x200, 0x0000_0605), (0x20E, 32), (0x20F, 32), (0x210, 7200));

        var lockout = TpmLockout.Parse(answer, out _);

        Assert.True(lockout!.InLockout);
        Assert.Contains("LOCKED OUT", lockout.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_lockout_flag_is_unknown_when_the_answer_starts_after_it()
    {
        var lockout = TpmLockout.Parse(Answer(0, (0x20E, 1), (0x20F, 10)), out _);

        Assert.Equal(new TpmLockout(1, 10, 0, InLockout: null), lockout);
    }

    [Fact]
    public void An_error_a_short_answer_or_one_without_the_counter_is_no_answer()
    {
        Assert.Null(TpmLockout.Parse(Answer(0x0000_0921), out var refused));
        Assert.Contains("0x921", refused, StringComparison.Ordinal);

        Assert.Null(TpmLockout.Parse([0x80, 0x01, 0x00], out var tooShort));
        Assert.NotEmpty(tooShort);

        Assert.Null(TpmLockout.Parse(Answer(0, (0x200, 0), (0x201, 0)), out var incomplete));
        Assert.NotEmpty(incomplete);
    }

    [Fact]
    public void A_count_larger_than_the_answer_does_not_read_past_its_end()
    {
        var answer = Answer(0, (0x20E, 2), (0x20F, 32));
        answer[18] = 0xFF; // claims far more properties than follow

        Assert.Equal(new TpmLockout(2, 32, 0, InLockout: null), TpmLockout.Parse(answer, out _));
    }
}
