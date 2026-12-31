using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WinBest;

public record Effect(string Id, string Title, string Detail, uint ReadCode)
{
    public static readonly Effect[] All =
    [
        new("window", "Сворачивание и разворачивание", "Окна меняют размер без перехода.", 0x0048),
        new("client", "Анимации внутри окон", "Эффекты в приложениях, учитывающих настройки Windows.", 0x1042),
        new("menu", "Появление меню", "Классические меню открываются сразу.", 0x1002),
        new("selection", "Затухание пунктов меню", "Выбранный пункт исчезает без задержки.", 0x1014),
        new("tooltip", "Всплывающие подсказки", "Убирает анимацию появления подсказок.", 0x1016),
        new("combo", "Выпадающие списки", "Раскрывает списки без перехода.", 0x1004),
        new("scroll", "Плавная прокрутка списков", "Прокрутка без сглаживания в стандартных списках.", 0x1006)
    ];
    public static Effect Find(string id) => All.Single(e => e.Id == id);
}

public interface IEffects
{
    bool Read(Effect effect);
    void Write(Effect effect, bool enabled);
}

public class WindowsEffects : IEffects
{
    [StructLayout(LayoutKind.Sequential)]
    struct Animation { public uint Size; public int Enabled; }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    static extern bool Parameter(uint action, uint size, ref Animation value, uint flags);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    static extern bool Parameter(uint action, uint size, out int value, uint flags);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    static extern bool Parameter(uint action, uint size, nint value, uint flags);

    static void Check(bool success, Effect effect)
    {
        if (!success) throw new InvalidOperationException(effect.Title + " — " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
    }

    public bool Read(Effect effect)
    {
        if (effect.Id == "window")
        {
            Animation info = new() { Size = 8 };
            Check(Parameter(effect.ReadCode, info.Size, ref info, 0), effect);
            return info.Enabled != 0;
        }
        Check(Parameter(effect.ReadCode, 0, out int value, 0), effect);
        return value != 0;
    }

    public void Write(Effect effect, bool enabled)
    {
        const uint saveAndNotify = 0x01 | 0x02;
        int value = enabled ? 1 : 0;
        if (effect.Id == "window")
        {
            Animation info = new() { Size = 8, Enabled = value };
            Check(Parameter(effect.ReadCode + 1, info.Size, ref info, saveAndNotify), effect);
        }
        else Check(Parameter(effect.ReadCode + 1, 0, (nint)value, saveAndNotify), effect);
    }
}

public static class Storage
{
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinBest");
    public static void Save<T>(string path, T value, bool overwrite = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, value);
            stream.Flush(true);
        }
        File.Move(temp, path, overwrite);
    }
}

public record Snapshot(DateTimeOffset Created, string[] Disabled, bool Completed, Guid? PreviousAC = null,
    BackgroundWindow[]? Lowered = null);

public sealed class Profile(IEffects effects, string path, IPowerMode? powerMode = null, IWindowPriorities? priorities = null, bool allowPriorities = true, bool powerOnly = false)
{
    readonly IPowerMode power = powerMode ?? new PowerMode();
    readonly IWindowPriorities windows = priorities ?? new BackgroundPolicy();
    public bool Exists => File.Exists(path);

    public Snapshot Load()
    {
        var data = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path));
        if (data?.Disabled is not { } ids || (ids.Length == 0 && data.PreviousAC == null && data.Lowered is not { Length: > 0 })
            || (data.PreviousAC is Guid mode && !PowerMode.CanRestore(mode)) || ids.Any(id => !Effect.All.Any(e => e.Id == id))
            || (!allowPriorities && data.Lowered is { Length: > 0 }) || ids.Distinct().Count() != ids.Length
            || (powerOnly && (ids.Length > 0 || data.PreviousAC == null)))
            throw new InvalidDataException("Снимок повреждён. Файл сохранён для проверки — " + path);
        return data;
    }

    public Effect[] Preview(IEnumerable<string> ids) =>
        ids.Distinct().Select(Effect.Find).Where(effects.Read).ToArray();

    public ChangePlan Plan(IEnumerable<string> ids, bool boost)
    {
        Guid? mode = null;
        if (boost && power.PluggedIn)
        {
            var original = power.Read();
            if (PowerMode.CanRestore(original)) mode = original;
            else if (original != PowerMode.Performance) throw new InvalidOperationException("Неизвестный режим питания. Снимите выбор питания в профиле.");
        }
        return new(Preview(ids), mode);
    }

    public void Apply(Effect[] approved) => Apply(new ChangePlan(approved, null));
    public void Apply(ChangePlan plan)
    {
        if (Exists) throw new InvalidOperationException("Сначала восстановите предыдущий снимок.");
        if (plan.Empty) return;
        var approved = plan.Effects;
        if (powerOnly && approved.Length > 0) throw new InvalidOperationException("Этот снимок предназначен только для питания.");
        if (plan.PreviousAC is Guid mode && (!PowerMode.CanRestore(mode) || !power.PluggedIn || power.Read() != mode))
            throw new InvalidOperationException("Режим питания изменился. Повторите запуск.");
        var ids = approved.Select(e => e.Id).Distinct().ToArray();
        if (!Preview(ids).SequenceEqual(approved)) throw new InvalidOperationException("Настройки изменились. Обновите список.");
        var snapshot = new Snapshot(DateTimeOffset.Now, ids, false, plan.PreviousAC);
        Storage.Save(path, snapshot, false);
        try
        {
            foreach (var e in approved)
            {
                effects.Write(e, false);
                if (effects.Read(e)) throw new InvalidOperationException("Windows не применила параметр «" + e.Title + "».");
            }
            if (plan.PreviousAC != null)
            {
                power.Write(PowerMode.Performance);
                if (power.Read() != PowerMode.Performance) throw new InvalidOperationException("Windows не приняла режим питания.");
            }
            Storage.Save(path, snapshot with { Completed = true });
        }
        catch (Exception ex)
        {
            try { Restore(); }
            catch (Exception rollback) { throw new AggregateException("Откат не завершён. Снимок сохранён.", ex, rollback); }
            throw new InvalidOperationException("Изменения отменены. " + ex.Message, ex);
        }
    }

    public bool Lower(BackgroundWindow target)
    {
        if (!allowPriorities) throw new InvalidOperationException("Правила фона действуют только во время игры.");
        var exists = Exists;
        var original = exists ? Load() : new Snapshot(DateTimeOffset.Now, [], true);
        var changed = original.Lowered ?? [];
        if (changed.Contains(target)) return false;
        Storage.Save(path, original with { Lowered = [..changed, target] }, exists);
        if (windows.Lower(target)) return true;
        // The target may have gained focus or changed priority since the sample. We don't own that change.
        if (exists) Storage.Save(path, original);
        else File.Delete(path);
        return false;
    }

    public void Release(BackgroundWindow target)
    {
        if (!Exists) return;
        var saved = Load();
        if (saved.Lowered == null || !saved.Lowered.Contains(target)) return;
        windows.Restore(target);
        var remaining = saved.Lowered.Where(w => w != target).ToArray();
        if (remaining.Length == 0 && saved.PreviousAC == null && saved.Disabled.Length == 0) File.Delete(path);
        else Storage.Save(path, saved with { Lowered = remaining });
    }

    internal void ReleasePriorities()
    {
        if (!Exists) return;
        List<string> errors = [];
        foreach (var target in Load().Lowered ?? [])
        {
            try { Release(target); }
            catch (Exception ex) { errors.Add(ex.Message); }
        }
        if (errors.Count != 0) throw new InvalidOperationException(string.Join("\n", errors));
    }

    public void Restore()
    {
        if (!Exists) return;
        List<string> errors = [];
        var snapshot = Load();
        // Keep interrupted baseline restores visible after a crash or a failed write.
        if (!allowPriorities && snapshot.Completed) Storage.Save(path, snapshot with { Completed = false });
        foreach (var target in snapshot.Lowered ?? [])
        {
            try { windows.Restore(target); }
            catch (Exception ex) { errors.Add(ex.Message); }
        }
        if (snapshot.PreviousAC is Guid original)
        {
            try
            {
                // Preserve a newer power choice made by the user or OEM software.
                if (power.Read() == PowerMode.Performance)
                {
                    power.Write(original);
                    if (power.Read() != original) errors.Add("Питание от сети");
                }
            }
            catch (Exception ex) { errors.Add(ex.Message); }
        }
        foreach (var id in snapshot.Disabled.Reverse())
        {
            var e = Effect.Find(id);
            try
            {
                if (!effects.Read(e)) effects.Write(e, true);
                if (!effects.Read(e)) errors.Add(e.Title);
            }
            catch (Exception ex) { errors.Add(ex.Message); }
        }
        if (errors.Count > 0) throw new InvalidOperationException("Не удалось вернуть параметры. Снимок сохранён.\n" + string.Join("\n", errors));
        File.Delete(path);
    }
}
