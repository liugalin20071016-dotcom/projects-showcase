using System.Diagnostics;
using GeekFan.Core;

namespace GeekFan.Hardware;

/// <summary>
/// Fan control through the EC's second ACPI PM channel (PMC2, ports 0x68/0x6C) on the
/// ThinkBook 16p G5 IRX. Protocol: EF 61/62 &lt;rpm/100&gt; sets fan 1/2, EF 64 00 returns control
/// to the firmware, 7E &lt;addr hi&gt; &lt;addr lo&gt; reads EC RAM (fan speeds at 0x1FD0–0x1FD3).
/// Every transaction holds the mailbox mutex shared with ThinkBook Toolkit.
/// </summary>
public sealed class EcFanBackend : IFanBackend
{
    private const string MailboxMutexName = @"Global\ThinkBookToolkit.Ec68Ec6c";
    private const ushort DataPort = 0x68;
    private const ushort CommandPort = 0x6C;
    private const byte LegacyCommand = 0xEF;
    private const byte Fan1Command = 0x61;
    private const byte Fan2Command = 0x62;
    private const byte RestoreAutoCommand = 0x64;
    private const byte ReadRamCommand = 0x7E;
    private const byte Success = 0xAC;
    private const byte OutputFull = 0x01;
    private const byte InputFull = 0x02;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MutexTimeout = TimeSpan.FromSeconds(2);

    public FanSpeeds ReadSpeeds() => WithMailbox(() =>
    {
        var fan1 = ReadRam(0x1FD0) | ReadRam(0x1FD1) << 8;
        var fan2 = ReadRam(0x1FD2) | ReadRam(0x1FD3) << 8;
        return new FanSpeeds(fan1, fan2);
    });

    public void SetTargets(int fan1Rpm, int fan2Rpm)
    {
        Validate(fan1Rpm);
        Validate(fan2Rpm);
        WithMailbox(() =>
        {
            try
            {
                Command(Fan1Command, (byte)(fan1Rpm / 100));
                Command(Fan2Command, (byte)(fan2Rpm / 100));
            }
            catch
            {
                // Never leave the fans half-configured: fall back to the firmware before reporting.
                try { Command(RestoreAutoCommand, 0); } catch { }
                throw;
            }
            return true;
        });
    }

    public void RestoreAutomatic() => WithMailbox(() =>
    {
        Command(RestoreAutoCommand, 0);
        return true;
    });

    private static void Validate(int rpm)
    {
        if (rpm is < 0 or > 25500 || rpm % 100 != 0)
            throw new ArgumentOutOfRangeException(nameof(rpm), rpm, "目标转速必须为 0–25500 RPM，且为 100 的整数倍。");
    }

    private static void Command(byte subcommand, byte argument)
    {
        PrepareMailbox();
        WaitInputEmpty();
        InpOut.Write(CommandPort, LegacyCommand);
        WaitInputEmpty();
        InpOut.Write(DataPort, subcommand);
        WaitInputEmpty();
        InpOut.Write(DataPort, argument);
        WaitInputEmpty();
        WaitOutputFull();
        var response = InpOut.Read(DataPort);
        if (response != Success)
            throw new InvalidOperationException($"EC 命令 EF {subcommand:X2} 返回 0x{response:X2}。");
    }

    private static byte ReadRam(ushort address)
    {
        PrepareMailbox();
        WaitInputEmpty();
        InpOut.Write(CommandPort, ReadRamCommand);
        WaitInputEmpty();
        InpOut.Write(DataPort, (byte)(address >> 8));
        WaitInputEmpty();
        InpOut.Write(DataPort, (byte)address);
        WaitInputEmpty();
        WaitOutputFull();
        return InpOut.Read(DataPort);
    }

    /// <summary>
    /// A byte left in the output buffer belongs to nobody who holds the mutex. Give its owner a moment,
    /// then discard it; refuse to continue if the buffer keeps refilling.
    /// </summary>
    private static void PrepareMailbox()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if ((Status() & OutputFull) == 0)
                return;
            Thread.Sleep(10);
            if ((Status() & OutputFull) != 0)
                InpOut.Read(DataPort);
        }
        throw new InvalidOperationException("EC 输出缓冲区持续有数据，可能有其他程序在使用 EC。");
    }

    private static byte Status() => InpOut.Read(CommandPort);

    private static void WaitInputEmpty() => Wait(s => (s & InputFull) == 0, "等待 EC 接收命令超时。");

    private static void WaitOutputFull() => Wait(s => (s & OutputFull) != 0, "等待 EC 响应超时。");

    private static void Wait(Func<byte, bool> condition, string error)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < StepTimeout)
        {
            if (condition(Status()))
                return;
            Thread.SpinWait(64);
        }
        throw new TimeoutException(error);
    }

    private static T WithMailbox<T>(Func<T> operation)
    {
        using var mutex = new Mutex(false, MailboxMutexName);
        var acquired = false;
        try
        {
            try
            {
                acquired = mutex.WaitOne(MutexTimeout);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }
            if (!acquired)
                throw new TimeoutException("等待 EC 互斥锁超时。");
            return operation();
        }
        finally
        {
            if (acquired)
                mutex.ReleaseMutex();
        }
    }
}
