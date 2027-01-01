// In-memory reflection fixture, compiled only in the tests.
using System;
using System.Collections.Generic;
using System.Linq;

namespace Performix.Tests.MockSdk
{
    public interface ITuningLibrary
    {
        void Initialize();
        bool InitializeCheck();
        bool IsAutomatedProcessRunning { get; }
        void RefreshActiveValuesFromHardwareAccess(bool force);
        List<Control> GetAvailableControls();
        bool IsControlTunableRealTime(uint id);
        Result ProposeChange(List<ClientTuningProposal> changes, out List<ClientTuningProposal> deltas,
            out bool reboot, bool a, bool b);
        Result ApplyChanges(bool force);
        void DiscardChanges();
    }

    public sealed class Control
    {
        public Control() { Units = ""; SupportedValues = new List<decimal>(); }
        public uint Id { get; set; }
        public string Units { get; set; }
        public decimal ActiveValue { get; set; }
        public decimal? Staged;
        public decimal ProposedValue { get { return Staged ?? ActiveValue; } }
        public List<decimal> SupportedValues { get; set; }
        public bool ReadOnly { get; set; }
        public bool Enabled { get; set; }
        public bool RequiresReboot { get; set; }
    }

    public sealed class ClientTuningProposal
    {
        public uint Id { get; set; }
        public decimal Value { get; set; }
        public bool Enabled { get; set; }
        public bool RebootRequired { get; set; }
    }

    public sealed class Result
    {
        public string GeneralCode { get; private set; }
        public Result(bool success) { GeneralCode = success ? "Success" : "Failed"; }
        public static implicit operator bool(Result result) { return result.GeneralCode == "Success"; }
    }

    public sealed class TuningLibrary : ITuningLibrary
    {
        public readonly Dictionary<uint, Control> Controls = new Dictionary<uint, Control>();
        private readonly List<ClientTuningProposal> pending = new List<ClientTuningProposal>();
        public int Reads, Proposals, Applies, Discards;
        public bool IsAutomatedProcessRunning { get; set; }
        public bool FailFirstApply, MismatchFirstApply, ExtraChange, Reboot;
        public Action<TuningLibrary> OnRead = delegate { };
        public Action<TuningLibrary> OnPropose = delegate { };

        public TuningLibrary()
        {
            uint[] ids = { 48, 47, 34, 79, 83, 29, 30, 31, 32, 42, 43, 96, 97 };
            int[] values = { 65, 90, 0, 0, 0, 49, 49, 48, 47, 46, 45, 44, 43 };
            for (int i = 0; i < ids.Length; i++)
            {
                var range = i < 2 ? Enumerable.Range(15, 101) :
                    i < 5 ? Enumerable.Range(-80, 81) : Enumerable.Range(25, 25);
                Controls.Add(ids[i], new Control {
                    Id = ids[i], ActiveValue = values[i], Enabled = true,
                    Units = i < 2 ? "W" : i < 5 ? "mV" : "x",
                    SupportedValues = range.Select(n => (decimal)n).ToList()
                });
            }
        }

        public void Initialize() { }
        public bool InitializeCheck() { return true; }
        public void RefreshActiveValuesFromHardwareAccess(bool force)
        {
            Reads++;
            OnRead(this);
        }
        public List<Control> GetAvailableControls() { return Controls.Values.ToList(); }
        public bool IsControlTunableRealTime(uint id) { return !Controls[id].ReadOnly; }
        public Result ProposeChange(List<ClientTuningProposal> changes, out List<ClientTuningProposal> deltas,
            out bool reboot, bool a, bool b)
        {
            Proposals++;
            pending.Clear();
            pending.AddRange(changes);
            foreach (var change in changes) Controls[change.Id].Staged = change.Value;
            OnPropose(this);
            reboot = Reboot;
            deltas = changes.Select(c => new ClientTuningProposal {
                Id = c.Id, Value = c.Value, Enabled = Controls[c.Id].Enabled
            }).ToList();
            if (ExtraChange) deltas.Add(new ClientTuningProposal { Id = 999, Value = 1, Enabled = true });
            return new Result(true);
        }

        public Result ApplyChanges(bool force)
        {
            Applies++;
            foreach (var control in Controls.Values) control.Staged = null;
            for (int i = 0; i < pending.Count; i++)
            {
                var c = pending[i];
                if (Applies == 1 && MismatchFirstApply && i == 0) continue;
                Controls[c.Id].ActiveValue = c.Value;
                if (Applies == 1 && FailFirstApply) return new Result(false);
            }
            pending.Clear();
            return new Result(true);
        }
        public void DiscardChanges()
        {
            Discards++;
            pending.Clear();
            foreach (var control in Controls.Values) control.Staged = null;
        }
    }
}
