using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WinBest;

public interface IPowerMode
{
    bool PluggedIn { get; }
    Guid Read();
    void Write(Guid mode);
}

public sealed class PowerMode : IPowerMode
{
    public static readonly Guid Performance = new("ded574b5-45a0-4f42-8737-46345c09c238");
    public static readonly Guid Economy = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    public static bool CanRestore(Guid id) => id == Guid.Empty || id == Economy;
    public static string Describe(Guid id) => id == Guid.Empty ? "Сбалансированный" :
        id == Performance ? "Максимальная производительность" : id == Economy ? "Энергосбережение" : "Другой режим";

    [DllImport("powrprof.dll")] static extern uint PowerGetUserConfiguredACPowerMode(out Guid value);
    [DllImport("powrprof.dll")] static extern uint PowerSetUserConfiguredACPowerMode(in Guid value);
    public bool PluggedIn => PcMonitor.OnAC;
    static void Check(uint error)
    {
        if (error != 0) throw new Win32Exception((int)error);
    }
    public Guid Read()
    {
        Check(PowerGetUserConfiguredACPowerMode(out var mode));
        return mode;
    }
    public void Write(Guid mode) => Check(PowerSetUserConfiguredACPowerMode(in mode));
}

public record ChangePlan(Effect[] Effects, Guid? PreviousAC)
{
    public bool Empty => Effects.Length == 0 && PreviousAC == null;
    public string Description => string.Join("\n", Effects.Select(e => "•  Отключить — " + e.Title)
        .Concat(PreviousAC is Guid mode ? new[] { $"•  Питание от сети — {PowerMode.Describe(mode)} → Максимальная производительность" } : []));
}
