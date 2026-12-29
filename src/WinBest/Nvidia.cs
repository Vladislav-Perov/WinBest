using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace WinBest;

public record DriverValue(uint Value, bool Override);
public record DriverProfile(string Name, uint Apps, DriverValue Power, DriverValue Limit);
public record DriverBackup(string Exe, DriverProfile Before, uint? Power, uint? Limit);
public interface IDriverProfiles
{
    DriverProfile Read(string exe);
    void Update(string exe, DriverProfile expected, DriverValue? power, DriverValue? limit);
}

// NVIDIA NVAPI DRS V1 structures (nvapi.h, pack 4 for NVDRS_SETTING_V1).
// Only existing application profiles. Never create or select a global profile.
internal sealed class NvidiaDriver : IDriverProfiles
{
    const uint PowerId = 0x1057EB71, LimitId = 0x10835002;
    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern nint Query(uint id);
    delegate int Init();
    delegate int Open(out nint session);
    delegate int Session(nint session);
    delegate int Find(nint session, byte[] app, out nint profile, [In, Out] byte[] application);
    delegate int Info(nint session, nint profile, [In, Out] byte[] data);
    delegate int Get(nint session, nint profile, uint id, [In, Out] byte[] setting);
    delegate int Reset(nint session, nint profile, uint id);
    static T Api<T>(uint id) where T : Delegate
    {
        var ptr = Query(id);
        if (ptr == 0) throw new NotSupportedException("Функция NVAPI недоступна.");
        return Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }
    static void Check(int status)
    {
        if (status != 0) throw new InvalidOperationException(status switch
        {
            -166 => "Для этой игры нет профиля NVIDIA. Добавьте её в панели управления NVIDIA.",
            -137 or -175 => "Драйвер отказал в доступе. Проверьте права и настройки NVIDIA.",
            _ => $"Драйвер NVIDIA вернул ошибку {status}."
        });
    }
    static byte[] Structure(int size)
    {
        var b = new byte[size];
        BitConverter.TryWriteBytes(b.AsSpan(), size | (1 << 16));
        return b;
    }
    static string Name(byte[] b, int offset) => Encoding.Unicode.GetString(b, offset, 4096).Split('\0')[0];
    const int SettingSize = 12320, ValueOffset = 8220;
    static DriverValue ReadValue(nint session, nint profile, uint id)
    {
        var b = Structure(SettingSize);
        int status = Api<Get>(0x73bf8338)(session, profile, id, b);
        if (status == -160) return new(id == PowerId ? 5u : 0u, false);
        Check(status);
        if (BitConverter.ToUInt32(b, 4104) != 0) throw new InvalidDataException("Неизвестный тип настройки NVIDIA.");
        bool local = BitConverter.ToUInt32(b, 4108) == 0 && BitConverter.ToUInt32(b, 4112) == 0;
        return new(BitConverter.ToUInt32(b, ValueOffset), local);
    }
    static void Set(nint session, nint profile, uint id, DriverValue? value)
    {
        if (value == null) return;
        if (!value.Override)
        {
            Check(Api<Reset>(0x53f0381e)(session, profile, id));
            return;
        }
        var b = Structure(SettingSize);
        BitConverter.TryWriteBytes(b.AsSpan(4100), id);
        BitConverter.TryWriteBytes(b.AsSpan(ValueOffset), value.Value);
        Check(Api<Info>(0x577dd202)(session, profile, b));
    }

    static DriverProfile Access(string exe, DriverProfile? expected, DriverValue? power, DriverValue? limit)
    {
        if (!Environment.Is64BitProcess || string.IsNullOrWhiteSpace(exe) || exe.Length >= 2048 || Path.GetFileName(exe) != exe ||
            !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || exe.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("Нужен корректный исполняемый файл игры и 64-битная Windows.");
        nint session = 0;
        Check(Api<Init>(0x0150e828)());
        try
        {
            Check(Api<Open>(0x0694d52e)(out session));
            Check(Api<Session>(0x375dbd6b)(session));
            byte[] app = Structure(12296), key = new byte[4096];
            Encoding.Unicode.GetBytes(exe, key);
            Check(Api<Find>(0xeee566b2)(session, key, out var profile, app));
            if (profile == 0 || profile == -1 || !string.Equals(Path.GetFileName(Name(app,8)), exe, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Не удалось подтвердить привязку NVIDIA к игре.");
            var info = Structure(4116);
            Check(Api<Info>(0x61cd6fd6)(session, profile, info));
            var current = new DriverProfile(Name(info,4), BitConverter.ToUInt32(info,4108),
                ReadValue(session, profile, PowerId), ReadValue(session, profile, LimitId));
            if (current.Apps == 0 || string.IsNullOrEmpty(current.Name) || current.Name.StartsWith("Base Profile",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Изменения общего профиля NVIDIA запрещены.");
            if (expected != null)
            {
                if (expected != current) throw new InvalidOperationException("Параметры драйвера изменились. Прочитайте их ещё раз.");
                Set(session, profile, PowerId, power);
                Set(session, profile, LimitId, limit);
                Check(Api<Session>(0xfcbc7e14)(session));
            }
            return current;
        }
        finally
        {
            if (session != 0) Api<Session>(0xdad9cff8)(session);
            Api<Init>(0xd22bdd7e)();
        }
    }

    public DriverProfile Read(string exe) => Access(exe, null, null, null);
    public void Update(string exe, DriverProfile expected, DriverValue? power, DriverValue? limit) => Access(exe, expected, power, limit);
}

public sealed class DriverTuning(IDriverProfiles driver, string path)
{
    public bool Exists => File.Exists(path);
    public DriverBackup Load()
    {
        var data = JsonSerializer.Deserialize<DriverBackup>(File.ReadAllText(path));
        if (data?.Before?.Power == null || data.Before.Limit == null || data.Before.Power.Value > 5 || data.Before.Limit.Value > 1023 ||
            data.Power is not (null or 1) || data.Limit is > 1000 or (> 0 and < 20) || (data.Power == null && data.Limit == null))
            throw new InvalidDataException("Повреждён снимок NVIDIA. Файл сохранён.");
        return data;
    }

    public void Apply(string exe, DriverProfile before, bool boost, uint? cap)
    {
        if (Exists || cap is > 1000 or (> 0 and < 20) || before.Power.Value > 5 || before.Limit.Value > 1023)
            throw new InvalidOperationException("Проверьте значения и предыдущий снимок NVIDIA.");
        uint? power = boost && before.Power.Value != 1 ? 1u : null;
        if (cap == before.Limit.Value) cap = null;
        if (power == null && cap == null) throw new InvalidOperationException("Выбранные параметры уже действуют.");
        if (driver.Read(exe) != before) throw new InvalidOperationException("Параметры NVIDIA изменились. Прочитайте их ещё раз.");
        Storage.Save(path, new DriverBackup(exe, before, power, cap), false);
        try
        {
            driver.Update(exe, before, power.HasValue ? new(1,true) : null, cap.HasValue ? new(cap.Value,true) : null);
            var current = driver.Read(exe);
            if ((power != null && current.Power.Value != power) || (cap != null && current.Limit.Value != cap))
                throw new InvalidOperationException("Драйвер не подтвердил новые значения.");
        }
        catch (Exception ex)
        {
            try { Restore(); }
            catch (Exception undo) { throw new AggregateException("Снимок NVIDIA сохранён. Повторите восстановление.", ex, undo); }
            throw;
        }
    }

    public void Restore()
    {
        var backup = Load();
        var current = driver.Read(backup.Exe);
        if (current.Name != backup.Before.Name) throw new InvalidOperationException("Профиль NVIDIA изменился. Возврат остановлен.");
        // Do not overwrite subsequent user choices, including inheritance from a global setting.
        var power = current.Power.Override && current.Power.Value == backup.Power ? backup.Before.Power : null;
        var cap = current.Limit.Override && current.Limit.Value == backup.Limit ? backup.Before.Limit : null;
        if (power != null || cap != null)
        {
            driver.Update(backup.Exe, current, power, cap);
            var result = driver.Read(backup.Exe);
            static bool Same(DriverValue now, DriverValue? old) => old == null || (old.Override ? now == old : !now.Override);
            if (!Same(result.Power, power) || !Same(result.Limit, cap)) throw new InvalidOperationException("Проверьте профиль NVIDIA. Снимок сохранён.");
        }
        File.Delete(path);
    }
}
