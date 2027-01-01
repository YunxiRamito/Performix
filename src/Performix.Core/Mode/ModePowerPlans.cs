using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace PreySense.Mode;

/// <summary>Choose an existing Windows base plan for an Acer mode. No plan settings are edited.</summary>
public static class ModePowerPlans
{
    private static readonly Guid Saver = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid High = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid Ultimate = new("e9a42b02-d5df-448d-aa00-03f14749eb61");
    private static readonly object Gate = new();
    private static readonly WindowsPlans Windows = new();

    private static (Guid Template, string Label) Target(byte mode) => mode switch
    {
        6 => (Saver, "Power saver"),
        0 => (Balanced, "Windows balanced"),
        1 => (High, "High performance"),
        4 or 5 => (Ultimate, "Ultimate performance"),
        _ => (Guid.Empty, string.Empty)
    };

    public static string LabelKey(byte mode) => Target(mode).Label;

    public static Guid? ActiveScheme()
    {
        try { return Windows.Active(); }
        catch (Exception) { return null; }
    }

    // Older versions stored a single unlabelled backup. Two Ultimate copies
    // can have identical schedules despite having different processor minima.
    public static bool IsUniqueSchedule(Guid active, CpuScheduling.CpuScheduleConfig current)
    {
        try
        {
            var candidates = Windows.Enumerate().ToHashSet();
            if (Windows.AcRange(High) != null) candidates.Add(High);
            return IsUniqueSchedule(active, current, candidates, CpuScheduling.ReadScheme) &&
                Windows.Active() == active;
        }
        catch (Exception) { return false; }
    }

    internal static bool IsUniqueSchedule(Guid active, CpuScheduling.CpuScheduleConfig current,
        IEnumerable<Guid> candidates, Func<Guid, CpuScheduling.CpuScheduleConfig?> read)
    {
        bool found = false;
        foreach (var id in candidates)
        {
            if (read(id) is not { } value) return false;
            bool same = value.Ac == current.Ac && value.Dc == current.Dc;
            if (id == active) found = same;
            else if (same) return false;
        }
        return found;
    }

    public static bool TryResolve(byte mode, out Guid scheme, out string error) =>
        TryResolve(mode, Windows, out scheme, out error);

    public static bool TryActivate(byte mode, out Guid scheme, out string error)
    {
        lock (Gate) return TryActivate(mode, Windows, out scheme, out error);
    }

    internal interface IPlans
    {
        Guid? Active();
        IReadOnlyList<Guid> Enumerate();
        string? Name(Guid id);
        (uint Min, uint Max)? AcRange(Guid id);
        bool Activate(Guid id);
        bool ActivateViaPowerCfg(Guid id, out string error);
    }

    internal static bool TryResolve(byte mode, IPlans plans, out Guid scheme, out string error) =>
        TrySelect(mode, plans, false, out scheme, out error);

    internal static bool TryActivate(byte mode, IPlans plans, out Guid scheme, out string error) =>
        TrySelect(mode, plans, true, out scheme, out error);

    private static bool TrySelect(byte mode, IPlans plans, bool activate, out Guid scheme, out string error)
    {
        scheme = Guid.Empty;
        var (template, label) = Target(mode);
        if (template == Guid.Empty)
        {
            error = $"Unknown performance mode {mode}.";
            return false;
        }

        try
        {
            if (plans.Active() is not Guid original || original == Guid.Empty)
            {
                error = "Could not read the active Windows power plan.";
                return false;
            }

            var selected = Find(plans, template, original, label);
            if (selected == Guid.Empty)
            {
                error = template == Ultimate
                    ? "No readable Ultimate performance plan has both AC processor states set to 100%."
                    : $"No readable {label} power plan was found.";
                return false;
            }

            if (activate)
            {
                // Do not take back a plan that another app or the user changed during discovery.
                if (plans.Active() != original)
                {
                    error = "The active Windows power plan changed during selection.";
                    return false;
                }
                if (original != selected && !plans.Activate(selected))
                {
                    // Some Windows installations allow powercfg to select a plan even
                    // when PowerSetActiveScheme fails in this process. Recheck ownership
                    // and the exact same plan before retrying, then verify either route.
                    var afterNative = plans.Active();
                    if (afterNative == original && MeetsRequirements(plans, selected, template))
                    {
                        if (!plans.ActivateViaPowerCfg(selected, out var detail))
                        {
                            error = $"Windows could not activate {label} ({selected}). {detail}".TrimEnd();
                            return false;
                        }
                    }
                }
                if (plans.Active() != selected || !MeetsRequirements(plans, selected, template))
                {
                    error = $"Windows did not confirm {label} ({selected}) with the required processor settings.";
                    return false;
                }
            }
            scheme = selected;
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = $"Could not select {label}. {ex.Message}";
            return false;
        }
    }

    private static Guid Find(IPlans plans, Guid template, Guid active, string label)
    {
        var visible = plans.Enumerate();
        // Copies receive random GUIDs. Windows resolves the template resource to the current
        // display language even if the template itself is hidden or lacks CPU settings.
        string? localized = plans.Name(template)?.Trim();
        string english = template == Balanced ? "Balanced" : label;
        foreach (var id in visible.OrderByDescending(id => id == active).ThenByDescending(id => id == template)
                     .ThenBy(id => id))
        {
            if (id == Guid.Empty) continue;
            if (id != template)
            {
                // A renamed built-in plan cannot impersonate another base plan.
                if (id == Saver || id == Balanced || id == High || id == Ultimate) continue;
                string? name = plans.Name(id)?.Trim();
                if (string.IsNullOrEmpty(name) ||
                    !(name.Equals(localized, StringComparison.OrdinalIgnoreCase) ||
                      name.Equals(english, StringComparison.OrdinalIgnoreCase))) continue;
            }
            if (MeetsRequirements(plans, id, template)) return id;
        }

        // On some systems High performance is absent from PowerEnumerate but its standard
        // GUID is directly readable. Never create a duplicate or fall back to a different tier.
        return template == High && !visible.Contains(High) && MeetsRequirements(plans, High, High)
            ? High : Guid.Empty;
    }

    private static bool MeetsRequirements(IPlans plans, Guid id, Guid template) =>
        plans.AcRange(id) is { } ac && ac.Min <= ac.Max && ac.Max <= 100 &&
        (template != Ultimate || (ac.Min == 100 && ac.Max == 100));

    private sealed class WindowsPlans : IPlans
    {
        private readonly CpuScheduling.WindowsScheme _power = new();
        public Guid? Active() => _power.Active();
        public bool Activate(Guid id) => _power.Activate(id);
        public bool ActivateViaPowerCfg(Guid id, out string error) =>
            _power.Run(["/setactive", id.ToString()], out error);

        public (uint Min, uint Max)? AcRange(Guid id) =>
            _power.Read(id, true, CpuScheduling.MinProcessorState, out uint min) == 0 &&
            _power.Read(id, true, CpuScheduling.MaxProcessorState, out uint max) == 0
                ? (min, max) : null;

        public IReadOnlyList<Guid> Enumerate()
        {
            const uint accessScheme = 16, noMoreItems = 259;
            var result = new List<Guid>();
            for (uint index = 0; ; index++)
            {
                uint size = 16;
                uint code = PowerEnumerate(0, 0, 0, accessScheme, index, out Guid id, ref size);
                if (code == noMoreItems) return result;
                if (code != 0) throw new Win32Exception((int)code);
                if (size != 16) throw new InvalidDataException("Windows returned an invalid power plan GUID.");
                result.Add(id);
            }
        }

        public string? Name(Guid id)
        {
            uint size = 0;
            if (PowerReadFriendlyName(0, ref id, 0, 0, null, ref size) != 0 ||
                size is < 2 or > 65536 || size % 2 != 0) return null;
            var bytes = new byte[size];
            if (PowerReadFriendlyName(0, ref id, 0, 0, bytes, ref size) != 0 ||
                size > bytes.Length || size % 2 != 0) return null;
            return Encoding.Unicode.GetString(bytes, 0, (int)size).TrimEnd('\0');
        }

        [DllImport("powrprof.dll")]
        private static extern uint PowerEnumerate(nint root, nint scheme, nint subgroup, uint accessor,
            uint index, out Guid id, ref uint size);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadFriendlyName(nint root, ref Guid scheme, nint subgroup,
            nint setting, [Out] byte[]? buffer, ref uint size);
    }
}
