using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using System.Windows.Threading;
using Pulse.Core.Modules;
using Pulse.Core.Modules.Metrics;
using Pulse.Core.Modules.Setup;
using Pulse.Core.Rules;

namespace Pulse.UI.ViewModels
{
    /// <summary>
    /// What keeps the user on the way: the next thing to set up, the way back after a removal, what was just done, and
    /// the jump from a finding to the thing it is about.
    /// </summary>
    public partial class MainViewModel
    {
        /// <summary>How long a removal can be taken back from the status line.</summary>
        private static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(15);

        /// <summary>The window shows this page.</summary>
        public event Action<PulsePage> PageRequested;

        public ICommand NextStepCommand { get; private set; }
        public ICommand DismissNextStepCommand { get; private set; }
        public ICommand UndoCommand { get; private set; }

        private void CreateGuidanceCommands()
        {
            NextStepCommand        = new RelayCommand(ExecuteNextStep);
            DismissNextStepCommand = new RelayCommand(ExecuteDismissNextStep);
            UndoCommand            = new RelayCommand(ExecuteUndo, () => HasUndo);

            Metrics.SelectElementsRequested = ids => _selectionFacade.SelectElements(ids);
            Metrics.OpenEntityRequested     = OpenEntity;
            Metrics.FixRequested            = OpenFix;
        }

        // ── Next step ────────────────────────────────────────────────────────

        private readonly HashSet<SetupStepKind> _dismissedSteps = new HashSet<SetupStepKind>();

        private SetupStep _nextStep;
        /// <summary>The most important thing that is left to set up. Null when there is none.</summary>
        public SetupStep NextStep
        {
            get => _nextStep;
            private set
            {
                if (!SetField(ref _nextStep, value)) return;
                OnPropertyChanged(nameof(HasNextStep));
            }
        }

        public bool HasNextStep => _nextStep != null;

        private void UpdateNextStep()
        {
            NextStep = SetupGuide.Build(
                    _appController.CurrentData,
                    _appController.ActiveSettings,
                    _topologyAssignments,
                    _configurationSnapshots.GetSnapshot().DeviceConfig)
                .FirstOrDefault(step => !_dismissedSteps.Contains(step.Kind));
        }

        private void ExecuteNextStep()
        {
            SetupStep step = NextStep;
            if (step == null) return;

            switch (step.Kind)
            {
                case SetupStepKind.NoDevices:
                case SetupStepKind.EmptyParameter:
                    OpenSettings(step.ParameterKeys);
                    break;
                case SetupStepKind.NoTypes:
                    if (step.LibraryIsEmpty) ExecuteOpenDeviceConfigurator();
                    else OpenEntity(step.EntityId);
                    break;
                case SetupStepKind.NoSymbols:
                    ExecuteOpenSymbolMapping();
                    break;
            }
        }

        /// <summary>Closed is closed until Pulse is opened again; another step may still come after the next change.</summary>
        private void ExecuteDismissNextStep()
        {
            if (NextStep == null) return;
            _dismissedSteps.Add(NextStep.Kind);
            NextStep = null;
        }

        // ── From a finding to its cause ──────────────────────────────────────

        /// <summary>Shows a panel, loop, circuit or device in the tree and makes it the one the pages are about.</summary>
        private void OpenEntity(string entityId)
        {
            if (string.IsNullOrEmpty(entityId)) return;

            if (!Topology.IsShown(entityId))
            {
                Topology.SearchText = string.Empty;
                if (!Topology.IsShown(entityId)) ShowWarningsOnly = false;
            }
            if (Topology.SelectById(entityId))
                PageRequested?.Invoke(PulsePage.Topology);
        }

        private void OpenFix(HealthFix fix)
        {
            switch (fix)
            {
                case HealthFix.Parameters:         OpenSettings(null); break;
                case HealthFix.DeviceConfigurator: ExecuteOpenDeviceConfigurator(); break;
                case HealthFix.Symbols:            ExecuteOpenSymbolMapping(); break;
            }
        }

        /// <summary>The numbers in the sidebar and the status line are the ones the Checks page adds up to.</summary>
        private void UpdateProblemCounts()
        {
            ModuleData data = _appController.CurrentData;
            IReadOnlyList<HealthIssueItem> health =
                data?.Analysis?.GetHealth(SystemAnalysisSnapshot.SystemScopeId);
            if (health == null || health.Count == 0)
            {
                TotalWarnings = data?.WarningCount ?? 0;
                TotalErrors   = data?.ErrorCount ?? 0;
                return;
            }
            TotalWarnings = health.Where(issue => issue.Status == HealthStatus.Warning).Sum(issue => issue.ProblemCount);
            TotalErrors   = health.Where(issue => issue.Status == HealthStatus.Error).Sum(issue => issue.ProblemCount);
        }

        /// <summary>Everything in the tree that a warning or an error is about.</summary>
        private static HashSet<string> EntitiesWithProblems(ModuleData data)
        {
            var ids = new HashSet<string>(
                data.RuleResults
                    .Where(result => result.Severity >= Severity.Warning && result.EntityId != null)
                    .Select(result => result.EntityId));

            IReadOnlyList<HealthIssueItem> health =
                data.Analysis?.GetHealth(SystemAnalysisSnapshot.SystemScopeId);
            if (health == null) return ids;
            foreach (HealthIssueItem issue in health.Where(issue => issue.Status != HealthStatus.Ok))
            {
                if (issue.EntityId != null) ids.Add(issue.EntityId);
                foreach (HealthSubject subject in issue.Subjects)
                    if (subject.EntityId != null) ids.Add(subject.EntityId);
            }
            return ids;
        }

        // ── What was just done ───────────────────────────────────────────────

        private string _messageAfterRefresh;

        /// <summary>
        /// Says what was done. The model is read again after most changes; the message is then still there when the
        /// reading is finished.
        /// </summary>
        private void SayAfterRefresh(string message)
        {
            _messageAfterRefresh = message;
            StatusText = message;
        }

        private void Say(string message)
        {
            if (IsLoading) _messageAfterRefresh = message;
            StatusText = message;
        }

        /// <summary>The message for a finished reading: what was done before it, or when the model was read.</summary>
        private void SayModelRead()
        {
            StatusText = _messageAfterRefresh
                ?? "Model read at " + DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
            _messageAfterRefresh = null;
        }

        // ── Undo ─────────────────────────────────────────────────────────────

        private DispatcherTimer _undoTimer;
        private Action _undo;

        private string _undoText;
        /// <summary>What was removed. Stays apart from the status text, so that reading the model does not hide it.</summary>
        public string UndoText
        {
            get => _undoText;
            private set
            {
                if (!SetField(ref _undoText, value)) return;
                OnPropertyChanged(nameof(HasUndo));
                RelayCommand.RaiseCanExecuteChanged();
            }
        }

        public bool HasUndo => !string.IsNullOrEmpty(_undoText);

        private void OfferUndo(string message, Action undo)
        {
            _undo    = undo;
            UndoText = message;

            if (_undoTimer == null)
            {
                _undoTimer = new DispatcherTimer { Interval = UndoTime };
                _undoTimer.Tick += (s, e) => ForgetUndo();
            }
            _undoTimer.Stop();
            _undoTimer.Start();
        }

        private void ForgetUndo()
        {
            _undoTimer?.Stop();
            _undo    = null;
            UndoText = null;
        }

        private void ExecuteUndo()
        {
            Action undo = _undo;
            ForgetUndo();
            undo?.Invoke();
        }
    }
}
