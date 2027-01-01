// Isolated from SDK discovery. The test project compiles this same code with an
// in-memory contract, without linking the Windows entry point or loading Intel.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Performix.XtuBridge
{
    internal sealed class IntelController
    {
        // Intel 7.14.2.14 KnobMetadataManager: watts, mV, then active-core
        // turbo ratios (not per-physical-core controls).
        private static readonly uint[] Ids = {48, 47, 34, 79, 83, 29, 30, 31, 32, 42, 43, 96, 97};
        private static readonly string[] Labels = { "PL1", "PL2", "Core", "Cache", "GPU", "1C", "2C", "3C", "4C", "5C", "6C", "7C", "8C" };
        private readonly Action<bool> guard;
        private readonly Action<string, string> prepare;
        private readonly object library;
        private readonly Type contract;
        private readonly Type proposal;

        private static void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }

        public IntelController(object library, Type contract, Type proposal, Action<bool> guard, Action<string, string> prepare)
        {
            this.library = library;
            this.contract = contract;
            this.proposal = proposal;
            this.guard = guard;
            this.prepare = prepare;
        }

        private object Call(string name, params object[] args)
        {
            var method = contract.GetMethod(name);
            if (method == null) throw new InvalidOperationException("Missing Intel method: " + name);
            var result = method.Invoke(library, args);
            if (method.ReturnType == typeof(void)) return DBNull.Value;
            if (result == null) throw new InvalidOperationException("Missing Intel result: " + name);
            return result;
        }

        private static T Field<T>(object data, string name)
        {
            var property = data.GetType().GetProperty(name);
            if (property == null) throw new InvalidOperationException("Missing Intel property: " + name);
            var value = property.GetValue(data, null);
            if (!(value is T)) throw new InvalidOperationException("Invalid Intel property: " + name);
            return (T)value;
        }

        private void CheckIdle()
        {
            var property = contract.GetProperty("IsAutomatedProcessRunning");
            Require(property != null && Object.Equals(property.GetValue(library, null), false), "XTU busy.");
        }

        private Dictionary<uint, object> Read(bool diagnostic = false)
        {
            Call("RefreshActiveValuesFromHardwareAccess", false);
            var controls = ((IList)Call("GetAvailableControls")).Cast<object>().ToDictionary(c => Field<uint>(c, "Id"));
            for (int i = 0; i < Ids.Length; i++)
            {
                uint id = Ids[i];
                if (diagnostic && !controls.ContainsKey(id)) continue;
                Require(controls.ContainsKey(id), "XTU control unavailable: " + id);
                string unit = i < 2 ? "W" : i < 5 ? "mV" : "x";
                Require(Field<string>(controls[id], "Units") == unit, "Unexpected unit for XTU control " + id);
            }
            return controls;
        }

        private static decimal[] Values(Dictionary<uint, object> controls)
        {
            return Ids.Select(id => Field<decimal>(controls[id], "ActiveValue")).ToArray();
        }

        private static void Validate(decimal[] v, bool restore)
        {
            Require(v.Length == Ids.Length && 15 <= v[0] && v[0] <= v[1] && v[1] <= 115,
                "Invalid or unrestorable PL1/PL2.");
            for (int i = 2; i < 5; i++)
                Require(v[i] >= -80 && v[i] <= 0, "Invalid or unrestorable voltage offset.");
            for (int i = 5; i < v.Length; i++)
                Require(v[i] >= 25 && v[i] <= (restore ? 49 : 46) && v[i] == Decimal.Truncate(v[i])
                    && (i == 5 || v[i] <= v[i - 1]), "Invalid or unrestorable turbo ratios.");
        }

        private static string Format(decimal[] values)
        {
            return "v1," + String.Join(",", values.Select(v => v.ToString(CultureInfo.InvariantCulture)));
        }

        private static decimal[] Snapshot(string data)
        {
            Require(data.Length <= 2048 && data.StartsWith("v1,", StringComparison.Ordinal), "Invalid recovery record.");
            var values = data.Substring(3).Split(',').Select(x => Decimal.Parse(x,
                NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)).ToArray();
            Validate(values, true);
            return values;
        }

        // Restore only fields this session moved, and only while they are still
        // at a value the session could have written. Preserve firmware/other edits.
        private static decimal[] RestoreTarget(decimal[] current, decimal[] original, decimal[] last,
            decimal[] pending, List<string> skipped)
        {
            var result = (decimal[])current.Clone();
            for (int i = 0; i < Ids.Length; i++)
            {
                if (current[i] == original[i] || (last[i] == original[i] && pending[i] == original[i])) continue;
                if (current[i] == last[i] || current[i] == pending[i]) result[i] = original[i];
                else skipped.Add(Labels[i]);
            }
            Validate(result, true);
            return result;
        }

        private static decimal[] ParsePreset(string[] args)
        {
            Require(args.Length == 7 && args[0] == "--apply", "Invalid request.");
            var a = args.Skip(1).Select(x => Int32.Parse(x, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)).ToArray();
            var v = new decimal[Ids.Length];
            v[0] = a[0];
            v[1] = a[1];
            for (int i = 2; i < 5; i++)
            {
                Require(a[i + 1] >= -81 && a[i + 1] <= 0, "Offset must be -81 to 0 ticks.");
                v[i] = a[i + 1] * 1000m / 1024;
            }
            for (int i = 5; i < v.Length; i++) v[i] = a[2];
            Validate(v, false);
            return v;
        }

        private static void Success(object result, string operation)
        {
            var outcome = Field<object>(result, "GeneralCode").ToString();
            var check = result.GetType().GetMethod("op_Implicit");
            Require(outcome == "Success" && check != null && Object.Equals(check.Invoke(null, new[] { result }), true),
                "XTU " + operation + " failed: " + outcome);
        }

        private void Apply(Dictionary<uint, object> current, decimal[] values, ref bool attempted, bool round)
        {
            var changes = Activator.CreateInstance(typeof(List<>).MakeGenericType(proposal)) as IList;
            var idField = proposal.GetProperty("Id");
            var valueField = proposal.GetProperty("Value");
            if (changes == null || idField == null || valueField == null)
                throw new InvalidOperationException("Invalid XTU proposal type.");
            var requested = new Dictionary<uint, decimal>();
            for (int i = 0; i < Ids.Length; i++)
            {
                uint id = Ids[i];
                object c = current[id];
                decimal old = Field<decimal>(c, "ActiveValue");
                if (values[i] == old) continue;
                var supported = Field<List<decimal>>(c, "SupportedValues");
                Require(supported.Count != 0, "XTU range unavailable: " + id);
                // The SDK may report rounded mV. Accept only the same hardware tick.
                if (round && i >= 2 && i <= 4)
                {
                    decimal target = values[i];
                    decimal nearest = supported.OrderBy(x => Math.Abs(x - target)).First();
                    Require(Math.Abs(nearest - target) <= 0.51m && nearest <= 0 && nearest >= -80,
                        "Unsupported XTU voltage: " + id);
                    values[i] = nearest;
                    if (nearest == old) continue;
                }
                Require(!Field<bool>(c, "ReadOnly") && Field<bool>(c, "Enabled") && !Field<bool>(c, "RequiresReboot")
                    && (bool)Call("IsControlTunableRealTime", id), "XTU control locked or requires reboot: " + id);
                Require(supported.Contains(old) && supported.Contains(values[i]), "XTU control value unsupported: " + id);
                var item = Activator.CreateInstance(proposal);
                if (item == null) throw new InvalidOperationException("XTU proposal unavailable.");
                idField.SetValue(item, id, null);
                valueField.SetValue(item, values[i], null);
                changes.Add(item);
                requested.Add(id, values[i]);
            }
            if (changes.Count == 0)
            {
                if (round) prepare(Format(Values(current)), Format(values));
                return;
            }
            var args = new object[5];
            args[0] = changes;
            args[2] = args[3] = args[4] = false;
            // Intel mutates its control objects during ProposeChange. Comparing
            // the returned delta to those live objects can hide an enable change.
            var original = current.ToDictionary(p => p.Key, p => Field<decimal>(p.Value, "ActiveValue"));
            var enabled = current.ToDictionary(p => p.Key, p => Field<bool>(p.Value, "Enabled"));
            string before = Format(Values(current));
            try
            {
                Success(Call("ProposeChange", args), "proposal");
                // The service can stage Turbo Boost off without listing it in
                // the delta, even for an otherwise accepted ratio-only request.
                var staged = ((IList)Call("GetAvailableControls")).Cast<object>()
                    .ToDictionary(c => Field<uint>(c, "Id"));
                object turbo;
                if (original.ContainsKey(26) && original[26] == 1m &&
                    staged.TryGetValue(26, out turbo) && Field<decimal>(turbo, "ProposedValue") == 0m)
                    throw new InvalidOperationException((bool)args[2]
                        ? "XTU would disable Turbo Boost and require reboot."
                        : "XTU would disable Turbo Boost.");
                Require(!(bool)args[2], "XTU proposal requires reboot.");
                var seen = new HashSet<uint>();
                foreach (object delta in (IList)args[1])
                {
                    uint id = Field<uint>(delta, "Id");
                    decimal value = Field<decimal>(delta, "Value");
                    Require(!Field<bool>(delta, "RebootRequired") && current.ContainsKey(id)
                        && enabled[id] == Field<bool>(delta, "Enabled"),
                        "XTU changed another setting: " + id);
                    if (requested.ContainsKey(id))
                    {
                        Require(requested[id] == value && seen.Add(id), "Unexpected XTU proposal: " + id);
                    }
                    else Require(original[id] == value, "Unexpected XTU change: " + id);
                }
                Require(seen.Count == requested.Count, "XTU proposal incomplete.");
                Require(staged.Count == original.Count, "XTU control inventory changed.");
                foreach (var pair in staged)
                {
                    uint id = pair.Key;
                    Require(original.ContainsKey(id), "XTU control inventory changed.");
                    decimal expected = requested.ContainsKey(id) ? requested[id] : original[id];
                    Require(Field<decimal>(pair.Value, "ActiveValue") == original[id] &&
                        Field<bool>(pair.Value, "Enabled") == enabled[id] &&
                        Field<decimal>(pair.Value, "ProposedValue") == expected,
                        "Unexpected XTU staged control: " + id);
                }
                if (round) prepare(before, Format(values));
                guard(round);
                CheckIdle();
                attempted = true;
                Success(Call("ApplyChanges", false), "apply");
            }
            catch
            {
                try { Call("DiscardChanges"); } catch { }
                throw;
            }
            Require(Values(Read()).SequenceEqual(values), "XTU readback mismatch.");
        }

        public static void CheckArguments(string[] args)
        {
            if (args.Length == 1 && (args[0] == "--read" || args[0] == "--read-idle")) return;
            if ((args.Length == 3 || args.Length == 4) && args[0] == "--restore")
            {
                foreach (string arg in args.Skip(1)) Snapshot(arg);
                return;
            }
            ParsePreset(args);
        }

        public string Run(string[] args)
        {
            CheckArguments(args);
            bool restore = args[0] == "--restore";
            bool diagnostic = args[0] == "--read" || args[0] == "--read-idle";
            var controls = Read(diagnostic);
            if (diagnostic)
            {
                if (args[0] == "--read-idle")
                {
                    CheckIdle();
                    Require(controls.ContainsKey(26) && Field<decimal>(controls[26], "ActiveValue") == 1,
                        "Turbo Boost is off or unavailable.");
                }
                // Report actual values even if outside our allowed write/restore envelope.
                var locked = new List<string>();
                for (int i = 0; i < Ids.Length; i++)
                {
                    if (!controls.ContainsKey(Ids[i])) { locked.Add(Labels[i]); continue; }
                    var c = controls[Ids[i]];
                    if (Field<bool>(c, "ReadOnly") || !Field<bool>(c, "Enabled") ||
                        Field<bool>(c, "RequiresReboot") || !(bool)Call("IsControlTunableRealTime", Ids[i]))
                        locked.Add(Labels[i]);
                }
                return "v1," + String.Join(",", Ids.Select(id => controls.ContainsKey(id)
                    ? Field<decimal>(controls[id], "ActiveValue").ToString(CultureInfo.InvariantCulture) : "--"))
                    + "|" + String.Join(" / ", locked);
            }
            var baseline = Values(controls);
            var skipped = new List<string>();
            decimal[] target;
            if (restore)
            {
                var last = Snapshot(args[2]);
                target = RestoreTarget(baseline, Snapshot(args[1]), last,
                    args.Length == 4 ? Snapshot(args[3]) : last, skipped);
                if (baseline.SequenceEqual(target)) return Format(target) + "|" + String.Join(" / ", skipped);
            }
            else
            {
                Validate(baseline, true);
                target = ParsePreset(args);
            }
            guard(!restore);
            CheckIdle();
            bool attempted = false;
            try { Apply(controls, target, ref attempted, !restore); }
            catch (Exception e)
            {
                // A retry can finish a partial restore. Never re-apply tuning to
                // compensate for a failed attempt to remove it.
                if (!attempted || restore) throw;
                try
                {
                    var live = Read();
                    var rollback = RestoreTarget(Values(live), baseline, target, target, skipped);
                    Apply(live, rollback, ref attempted, false);
                    Require(skipped.Count == 0, "Another tool changed CPU settings.");
                }
                catch { throw new InvalidOperationException("XTU apply failed and rollback is unverified. Check tuning before retrying."); }
                throw new InvalidOperationException("Restored previous values. " + Error(e));
            }
            return Format(target) + (restore ? "|" + String.Join(" / ", skipped) : "");
        }

        private static string Error(Exception e)
        {
            if (e is InvalidOperationException) return e.Message;
            return "XTU operation failed: " + e.GetBaseException().GetType().Name;
        }

    }
}
