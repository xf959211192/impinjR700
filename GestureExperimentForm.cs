using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ImpinjR700
{
    /// <summary>
    /// 手势实验操作界面：负责 5 标签在线检查、阶段提示和自动落盘。
    /// </summary>
    public sealed class GestureExperimentForm : Form
    {
        private readonly Func<bool> _isReaderConnected;
        private readonly Func<bool> _ensureReading;
        private readonly Func<bool> _isSignalTestRunning;
        private readonly Func<IReadOnlyDictionary<string, LiveTagStatus>> _getLiveTagStatuses;
        private readonly Func<Func<string, string>> _getEpcResolverSnapshot;
        private readonly Action<string> _appendLog;
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 100 };
        private readonly TextBox _subjectIdBox = new() { Text = "S01", Width = 100 };
        private readonly TextBox _sessionIdBox = new() { Text = "01", Width = 80 };
        private readonly TextBox _outputDirectoryBox = new() { Width = 470 };
        private const string UnboundEpcOption = "（不绑定）";
        private const string BlankEpcOption = "（空白 EPC 标签）";
        private readonly ComboBox[] _epcSelectors = Enumerable.Range(1, 5)
            .Select(_ => new ComboBox { Width = 250, DropDownStyle = ComboBoxStyle.DropDownList })
            .ToArray();
        private readonly Button _refreshEpcButton = new() { Text = "扫描已读 EPC", AutoSize = true };
        private readonly BindingList<ExperimentTagMonitorRow> _tagRows = new();
        private readonly HashSet<string> _discoveredEpcs = new(StringComparer.OrdinalIgnoreCase);
        private readonly DataGridView _tagGrid = new();
        private readonly Label _rfidStatusLabel = CreateValueLabel();
        private readonly Label _tagOnlineLabel = CreateValueLabel();
        private readonly Label _experimentLabel = CreateValueLabel();
        private readonly Label _progressLabel = CreateValueLabel();
        private readonly Label _phaseLabel = new() { AutoSize = true, Font = new Font("Microsoft YaHei", 12, FontStyle.Bold), ForeColor = Color.FromArgb(31, 78, 121) };
        private readonly Label _gestureLabel = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Microsoft YaHei", 48, FontStyle.Bold), ForeColor = Color.FromArgb(31, 78, 121), Dock = DockStyle.Fill };
        private readonly Label _instructionLabel = new() { AutoSize = true, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Microsoft YaHei", 16, FontStyle.Bold), Dock = DockStyle.Fill };
        private readonly Label _remainingLabel = new() { AutoSize = true, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Microsoft YaHei", 16), Dock = DockStyle.Fill };
        private readonly GestureDiagramControl _gestureDiagram = new() { Dock = DockStyle.Fill };
        private readonly Button _previewButton = new() { Text = "预览手势", AutoSize = true };
        private readonly Button _startButton = new() { Text = "开始实验", AutoSize = true };
        private readonly Button _pauseButton = new() { Text = "暂停", AutoSize = true, Enabled = false };
        private readonly Button _invalidateButton = new() { Text = "当前样本作废", AutoSize = true, Enabled = false };
        private readonly Button _recaptureButton = new() { Text = "重新采集", AutoSize = true, Enabled = false };
        private readonly Button _endButton = new() { Text = "结束实验", AutoSize = true, Enabled = false };
        private volatile GestureExperimentSession? _session;
        private bool _waitingForTags;
        private volatile bool _simulation;
        private bool _exporting;

        public GestureExperimentForm(
            Func<bool> isReaderConnected,
            Func<bool> ensureReading,
            Func<IReadOnlyDictionary<string, LiveTagStatus>> getLiveTagStatuses,
            Func<Func<string, string>> getEpcResolverSnapshot,
            Action<string> appendLog,
            Func<bool>? isSignalTestRunning = null)
        {
            _isReaderConnected = isReaderConnected;
            _ensureReading = ensureReading;
            _getLiveTagStatuses = getLiveTagStatuses;
            _getEpcResolverSnapshot = getEpcResolverSnapshot;
            _appendLog = appendLog;
            _isSignalTestRunning = isSignalTestRunning ?? (() => false);

            Text = "RFID 手势实验";
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(880, 760);
            Size = new Size(980, 850);
            Font = new Font("Microsoft YaHei", 9F);
            _outputDirectoryBox.Text = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "ImpinjR700",
                "GestureExperiments");

            InitializeLayout();
            _timer.Tick += (_, _) => OnTimerTick();
            _timer.Start();
            RefreshLiveStatus();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
            }
            base.Dispose(disposing);
        }

        /// <summary>
        /// 由读写器回调线程调用，直接交给线程安全的实验会话保存原始记录。
        /// </summary>
        internal bool HasActiveExperiment =>
            _session?.Phase is not (null or GestureExperimentPhase.Ended or GestureExperimentPhase.Completed) || _exporting;

        public void CaptureRawRead(DateTime timestamp, string epc, double rssi, ushort antenna)
        {
            if (!_simulation)
            {
                _session?.CaptureRawRead(timestamp, epc, rssi, antenna);
            }
        }

        private void InitializeLayout()
        {
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                Padding = new Padding(12),
                AutoScroll = true
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 64));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 36));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            var setupGroup = new GroupBox { Text = "实验配置（6 类手势 × 每类 30 次，共 180 个试次）", Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10) };
            var setup = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, RowCount = 6 };
            setup.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            setup.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            setup.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            setup.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            setup.Controls.Add(new Label { Text = "受试者编号：", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            setup.Controls.Add(_subjectIdBox, 1, 0);
            setup.Controls.Add(new Label { Text = "实验编号：", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 0);
            setup.Controls.Add(_sessionIdBox, 3, 0);
            for (var index = 0; index < _epcSelectors.Length; index++)
            {
                var row = 1 + index / 2;
                var column = index % 2 == 0 ? 0 : 2;
                setup.Controls.Add(new Label { Text = $"F{index + 1} 绑定 EPC：", AutoSize = true, Anchor = AnchorStyles.Left }, column, row);
                setup.Controls.Add(_epcSelectors[index], column + 1, row);
            }

            setup.Controls.Add(new Label { Text = "可绑定标签：", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 4);
            setup.SetColumnSpan(_refreshEpcButton, 3);
            setup.Controls.Add(_refreshEpcButton, 1, 4);
            setup.Controls.Add(new Label { Text = "输出目录：", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 5);
            setup.SetColumnSpan(_outputDirectoryBox, 3);
            setup.Controls.Add(_outputDirectoryBox, 1, 5);
            setupGroup.Controls.Add(setup);
            root.Controls.Add(setupGroup, 0, 0);

            var statusPanel = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Padding = new Padding(4) };
            statusPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            statusPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            statusPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            statusPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            AddStatus(statusPanel, 0, "RFID 状态", _rfidStatusLabel);
            AddStatus(statusPanel, 1, "识别标签", _tagOnlineLabel);
            AddStatus(statusPanel, 2, "当前实验", _experimentLabel);
            AddStatus(statusPanel, 3, "实验进度", _progressLabel);
            root.Controls.Add(statusPanel, 0, 1);

            var presentation = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4, BackColor = Color.FromArgb(245, 249, 252), Padding = new Padding(12) };
            presentation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
            presentation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68));
            presentation.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            presentation.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            presentation.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            presentation.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            // 空闲和暂停时也预留一行的文字高度，避免模型在界面更新时跳动。
            _instructionLabel.MinimumSize = new Size(0, TextRenderer.MeasureText("请保持手势 0", _instructionLabel.Font).Height);
            _remainingLabel.MinimumSize = new Size(0, TextRenderer.MeasureText("倒计时 0.0 s", _remainingLabel.Font).Height);
            _phaseLabel.Text = "绑定 EPC 后开始采集，或开启模拟测试信号";
            presentation.Controls.Add(_phaseLabel, 0, 0);
            presentation.SetColumnSpan(_phaseLabel, 2);
            presentation.Controls.Add(_gestureLabel, 0, 1);
            presentation.Controls.Add(_gestureDiagram, 1, 1);
            presentation.Controls.Add(_instructionLabel, 0, 2);
            presentation.SetColumnSpan(_instructionLabel, 2);
            presentation.Controls.Add(_remainingLabel, 0, 3);
            presentation.SetColumnSpan(_remainingLabel, 2);
            root.Controls.Add(presentation, 0, 2);

            var tagGroup = new GroupBox { Text = "5 个标签实时状态", Dock = DockStyle.Fill, Padding = new Padding(8) };
            ConfigureTagGrid();
            tagGroup.Controls.Add(_tagGrid);
            root.Controls.Add(tagGroup, 0, 3);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 8, 0, 0) };
            buttons.Controls.AddRange(new Control[] { _startButton, _pauseButton, _invalidateButton, _recaptureButton, _endButton, _previewButton });
            root.Controls.Add(buttons, 0, 4);
            _startButton.Click += (_, _) => StartExperiment();
            _refreshEpcButton.Click += (_, _) => StartEpcDiscovery();
            _pauseButton.Click += (_, _) => TogglePause();
            _invalidateButton.Click += (_, _) => InvalidateCurrentTrial();
            _recaptureButton.Click += (_, _) => RequestRecapture();
            _endButton.Click += async (_, _) => await EndAndExportAsync(manualEnd: true);
            _previewButton.Click += (_, _) =>
            {
                using var preview = new GesturePreviewForm();
                preview.ShowDialog(this);
            };
        }

        private void ConfigureTagGrid()
        {
            _tagGrid.AutoGenerateColumns = false;
            _tagGrid.AllowUserToAddRows = false;
            _tagGrid.AllowUserToDeleteRows = false;
            _tagGrid.ReadOnly = true;
            _tagGrid.RowHeadersVisible = false;
            _tagGrid.Dock = DockStyle.Fill;
            _tagGrid.DataSource = _tagRows;
            _tagGrid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = nameof(ExperimentTagMonitorRow.Channel), HeaderText = "标签", Width = 70 });
            _tagGrid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = nameof(ExperimentTagMonitorRow.RssiDisplay), HeaderText = "RSSI", Width = 90 });
            _tagGrid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = nameof(ExperimentTagMonitorRow.ReadCount), HeaderText = "本次读取次数", Width = 120 });
            _tagGrid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = nameof(ExperimentTagMonitorRow.Status), HeaderText = "状态", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
        }

        private void StartExperiment()
        {
            if (_session != null)
            {
                return;
            }

            var simulation = _isSignalTestRunning();
            if (!simulation && !_isReaderConnected())
            {
                MessageBox.Show(this, "请在主窗口连接 RFID 读写器，或开启“模拟测试信号”。", "读写器未连接", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            GestureExperimentSession session;
            try
            {
                var resolveEpc = _getEpcResolverSnapshot();
                var tags = simulation ? Array.Empty<ExperimentTagDefinition>() : GetBoundTags().Select(tag =>
                {
                    var epc = resolveEpc(tag.Epc);
                    return tag with { Epc = epc, IsBlankEpc = string.IsNullOrWhiteSpace(epc) };
                }).ToArray();
                session = new GestureExperimentSession(simulation ? "SIM" : _subjectIdBox.Text,
                    simulation ? "01" : _sessionIdBox.Text, tags, GestureExperimentPlan.Create(), resolveEpc);
            }
            catch (Exception exception)
            {
                MessageBox.Show(this, exception.Message, "实验配置无效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (!simulation && !_ensureReading())
            {
                MessageBox.Show(this, "无法启动 RFID 读取，请检查读写器和天线配置。", "无法启动读取", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            _simulation = simulation;
            _session = session;
            SetConfigurationEnabled(false);
            _startButton.Enabled = false;
            _previewButton.Enabled = false;
            _pauseButton.Enabled = true;
            _invalidateButton.Enabled = !simulation;
            _recaptureButton.Enabled = !simulation;
            _endButton.Enabled = true;
            _waitingForTags = session.Tags.Count > 0;
            if (_waitingForTags)
            {
                _phaseLabel.Text = "正在检查已绑定标签是否在线…";
                _instructionLabel.Text = "请保持已绑定的实验标签位于读写范围内";
                _appendLog($"手势实验已启动，等待 {session.Tags.Count} 个已绑定标签在线。");
            }
            else
            {
                var now = DateTime.Now;
                session.Begin(now);
                _appendLog(simulation ? "手势实验已进入离线模拟，开始手势倒计时。" :
                    "手势实验未绑定 EPC，直接开始第一个手势倒计时；原始读取会保留为未配置标签。");
            }
            RefreshLiveStatus();
            UpdatePresentation(DateTime.Now);
        }

        private void StartEpcDiscovery()
        {
            if (_isSignalTestRunning())
            {
                RefreshLiveStatus();
                _instructionLabel.Text = "模拟测试可直接开始实验";
                return;
            }

            if (!_isReaderConnected())
            {
                MessageBox.Show(this, "请先在主窗口连接 RFID 读写器。", "读写器未连接", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (!_ensureReading())
            {
                MessageBox.Show(this, "无法启动 RFID 读取，请检查读写器和天线配置。", "无法启动读取", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            _phaseLabel.Text = "正在扫描可绑定 EPC…";
            _instructionLabel.Text = "请将目标标签放入读写范围，再从 F1～F5 下拉列表中选择绑定";
            _appendLog("正在扫描用于手势实验绑定的 EPC。");
            RefreshLiveStatus();
        }

        private void OnTimerTick()
        {
            RefreshLiveStatus();
            if (_session == null || _exporting)
            {
                return;
            }

            var now = DateTime.Now;
            if (_waitingForTags)
            {
                if (AreBoundExperimentTagsOnline(now))
                {
                    _waitingForTags = false;
                    _session.Begin(now);
                    _appendLog("所有已绑定实验标签在线，开始第一个手势倒计时。");
                }
                else
                {
                    UpdatePresentation(now);
                    return;
                }
            }

            var phase = _session.Advance(now);
            UpdatePresentation(now);
            if (phase == GestureExperimentPhase.Completed)
            {
                _ = EndAndExportAsync(manualEnd: false);
            }
        }

        private void RefreshLiveStatus()
        {
            var simulating = _session == null ? _isSignalTestRunning() : _simulation;
            var connected = _isReaderConnected();
            _rfidStatusLabel.Text = simulating ? "模拟测试" : connected ? "已连接" : "未连接";
            _rfidStatusLabel.ForeColor = simulating ? Color.SteelBlue : connected ? Color.DarkGreen : Color.DarkRed;
            var statusByEpc = _getLiveTagStatuses();
            var now = DateTime.Now;
            RefreshEpcSelectors(statusByEpc, now);
            var definitions = GetConfiguredTags();
            var resolveEpc = _getEpcResolverSnapshot();
            while (_tagRows.Count < definitions.Length)
            {
                _tagRows.Add(new ExperimentTagMonitorRow());
            }

            for (var index = 0; index < definitions.Length; index++)
            {
                var definition = definitions[index];
                var row = _tagRows[index];
                row.Channel = definition.Channel;
                var statusEpc = resolveEpc(definition.Epc);
                if ((definition.IsBlankEpc || !string.IsNullOrWhiteSpace(definition.Epc)) &&
                    statusByEpc.TryGetValue(statusEpc, out var status))
                {
                    row.Rssi = status.Rssi;
                    row.ReadCount = status.ReadCount;
                    row.Status = IsOnline(status.LastSeen, now) ? "正常" : "未读取";
                }
                else
                {
                    row.Rssi = double.NaN;
                    row.ReadCount = 0;
                    row.Status = definition.IsBlankEpc || !string.IsNullOrWhiteSpace(definition.Epc) ? "未读取" : "待绑定";
                }
            }

            _tagOnlineLabel.Text = $"{_tagRows.Count(item => item.Status == "正常")} / 5";
            _tagGrid.Refresh();
            _experimentLabel.Text = _session == null ? "未开始" : _simulation ? "离线模拟" : $"{_session.SubjectId}-{_session.SessionId}";
            _progressLabel.Text = _session == null ? "0 / 180" : $"{_session.CompletedPlannedTrialCount} / 180";
        }

        private void UpdatePresentation(DateTime now)
        {
            _previewButton.Enabled = !HasActiveExperiment;
            if (_session == null)
            {
                return;
            }

            if (_waitingForTags)
            {
                _phaseLabel.Text = "正在检查已绑定标签是否在线…";
                _gestureLabel.Text = "";
                _gestureDiagram.ClearPose();
                _instructionLabel.Text = "请保持已绑定的实验标签位于读写范围内";
                _remainingLabel.Text = "";
                return;
            }

            var phase = _session.Phase;
            var gesture = _session.CurrentGesture;
            var remaining = _session.GetPhaseRemaining(now);
            if (phase != GestureExperimentPhase.Paused)
            {
                if (phase is GestureExperimentPhase.Countdown or GestureExperimentPhase.Recording)
                {
                    _gestureDiagram.ShowGesture(gesture);
                    _gestureLabel.Text = gesture.ToString();
                }
                else if (phase is GestureExperimentPhase.Completed or GestureExperimentPhase.Ended)
                {
                    _gestureDiagram.ClearPose();
                    _gestureLabel.Text = "";
                }
            }
            var prefix = _simulation ? "模拟 · " : "";
            switch (phase)
            {
                case GestureExperimentPhase.Countdown:
                    _phaseLabel.Text = $"{prefix}下一手势 = 手势 {gesture}";
                    _instructionLabel.Text = $"请准备手势 {gesture}";
                    _remainingLabel.Text = $"倒计时 {remaining.TotalSeconds:F1} s";
                    break;
                case GestureExperimentPhase.Recording:
                    _phaseLabel.Text = _simulation ? $"模拟 · 展示手势 {gesture}" : $"正在采集：手势 {gesture}";
                    _instructionLabel.Text = $"请保持手势 {gesture}";
                    _remainingLabel.Text = _simulation ? $"剩余 {remaining.TotalSeconds:F1} s" :
                        $"剩余 {remaining.TotalSeconds:F1} s（有效分析区间 1～4 s）";
                    break;
                case GestureExperimentPhase.Resting:
                    _phaseLabel.Text = "当前试次已结束";
                    _instructionLabel.Text = "请放松并恢复初始姿态";
                    _remainingLabel.Text = $"休息 {remaining.TotalSeconds:F1} s";
                    break;
                case GestureExperimentPhase.Paused:
                    _phaseLabel.Text = "实验已暂停";
                    _instructionLabel.Text = "点击“继续”后从暂停位置恢复";
                    _remainingLabel.Text = "";
                    break;
                case GestureExperimentPhase.Completed:
                    _phaseLabel.Text = "180 个试次已完成";
                    _instructionLabel.Text = "正在自动生成原始记录和实验汇总";
                    _remainingLabel.Text = "";
                    break;
                default:
                    _phaseLabel.Text = "实验已结束";
                    _instructionLabel.Text = "已保存当前实验数据";
                    _remainingLabel.Text = "";
                    break;
            }
        }

        private void TogglePause()
        {
            if (_session == null || _waitingForTags)
            {
                return;
            }

            if (_session.Phase == GestureExperimentPhase.Paused)
            {
                _session.Resume(DateTime.Now);
                _pauseButton.Text = "暂停";
                _appendLog("手势实验已继续。");
            }
            else if (_session.Pause(DateTime.Now))
            {
                _pauseButton.Text = "继续";
                _appendLog("手势实验已暂停。");
            }
        }

        private void InvalidateCurrentTrial()
        {
            if (_session?.InvalidateCurrentTrial() == true)
            {
                _appendLog($"实验试次 {_session.CurrentTrialId} 已标记为作废，原始记录仍会保留并标记 is_trial_valid=0。");
                MessageBox.Show(this, "当前试次已标记作废；仍会完成当前 5 秒窗口并继续下一试次。", "样本已作废", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void RequestRecapture()
        {
            if (_session?.RequestRecapture() == true)
            {
                _appendLog($"实验试次 {_session.CurrentTrialId} 已标记作废，并将在休息后重新采集。" );
                MessageBox.Show(this, "当前试次会标记为作废，并在休息后以相同手势重新采集。", "已安排重新采集", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private async Task EndAndExportAsync(bool manualEnd)
        {
            if (_session == null || _exporting)
            {
                return;
            }

            _exporting = true;
            _timer.Stop();
            if (manualEnd)
            {
                _session.End(DateTime.Now);
            }
            _waitingForTags = false;
            UpdatePresentation(DateTime.Now);

            if (_simulation)
            {
                _session = null;
                _simulation = false;
                _exporting = false;
                SetConfigurationEnabled(true);
                _startButton.Enabled = true;
                _pauseButton.Enabled = false;
                _pauseButton.Text = "暂停";
                _endButton.Enabled = false;
                _previewButton.Enabled = true;
                _phaseLabel.Text = "模拟实验已结束";
                _instructionLabel.Text = "可开始新一轮模拟实验";
                _appendLog("手势模拟实验已结束。");
                _timer.Start();
                RefreshLiveStatus();
                return;
            }

            try
            {
                _phaseLabel.Text = "正在保存实验数据…";
                var result = await Task.Run(() => _session.Export(_outputDirectoryBox.Text));
                _appendLog($"手势实验数据已保存：原始记录 {result.RawReadCount} 条，{result.RawCsvPath}");
                _instructionLabel.Text = "实验数据已保存";
                _remainingLabel.Text = "";
                _pauseButton.Enabled = false;
                _invalidateButton.Enabled = false;
                _recaptureButton.Enabled = false;
                _endButton.Enabled = false;
                MessageBox.Show(this,
                    $"实验已保存。\n\n原始读取记录：{result.RawCsvPath}\n实验汇总：{result.SummaryCsvPath}\n有效完成试次：{result.CompletedValidTrialCount}",
                    "实验导出完成",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception exception)
            {
                _timer.Start();
                MessageBox.Show(this, $"实验数据保存失败：{exception.Message}", "导出失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                _appendLog($"手势实验导出失败：{exception.Message}");
            }
            finally
            {
                _exporting = false;
                _previewButton.Enabled = !HasActiveExperiment;
            }
        }

        private bool AreBoundExperimentTagsOnline(DateTime now)
        {
            if (!_isReaderConnected() || _session == null)
            {
                return false;
            }

            var statusByEpc = _getLiveTagStatuses();
            return _session.Tags.All(tag =>
                statusByEpc.TryGetValue(tag.IsBlankEpc ? string.Empty : tag.Epc, out var status) &&
                IsOnline(status.LastSeen, now));
        }
        private static bool IsOnline(DateTime lastSeen, DateTime now) => lastSeen != DateTime.MinValue && now - lastSeen <= TimeSpan.FromSeconds(3);
        private void RefreshEpcSelectors(IReadOnlyDictionary<string, LiveTagStatus> statusByEpc, DateTime now)
        {
            if (_session != null)
            {
                return;
            }

            var resolveEpc = _getEpcResolverSnapshot();
            var hasOnlineBlankEpc = statusByEpc.Any(item =>
                IsOnline(item.Value.LastSeen, now) && string.IsNullOrWhiteSpace(item.Key));
            var newlyObservedEpcs = statusByEpc
                .Where(item => IsOnline(item.Value.LastSeen, now))
                .Select(item => NormalizeEpc(item.Key))
                .Where(epc => !string.IsNullOrWhiteSpace(epc))
                .ToArray();

            var hasNewEpc = false;
            hasNewEpc |= _discoveredEpcs.RemoveWhere(epc => !StringComparer.OrdinalIgnoreCase.Equals(epc, resolveEpc(epc))) > 0;
            foreach (var epc in newlyObservedEpcs)
            {
                hasNewEpc |= _discoveredEpcs.Add(epc);
            }

            var needsBlankEpcOptionRefresh = _epcSelectors.Any(selector =>
                selector.Items.Contains(BlankEpcOption) != (hasOnlineBlankEpc || IsBlankEpcSelected(selector)));
            if (!hasNewEpc && !needsBlankEpcOptionRefresh && _epcSelectors.All(selector => selector.Items.Count > 0))
            {
                return;
            }

            var observedEpcs = _discoveredEpcs
                .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (var selector in _epcSelectors)
            {
                var selectedEpc = resolveEpc(NormalizeEpc(GetSelectedEpc(selector)));
                var isBlankEpcSelected = selectedEpc.Length == 0 && IsBlankEpcSelected(selector);
                selector.BeginUpdate();
                try
                {
                    selector.Items.Clear();
                    selector.Items.Add(UnboundEpcOption);
                    if (hasOnlineBlankEpc || isBlankEpcSelected)
                    {
                        selector.Items.Add(BlankEpcOption);
                    }
                    foreach (var epc in observedEpcs)
                    {
                        selector.Items.Add(epc);
                    }

                    if (!string.IsNullOrWhiteSpace(selectedEpc) &&
                        !observedEpcs.Contains(selectedEpc, StringComparer.OrdinalIgnoreCase))
                    {
                        selector.Items.Add(selectedEpc);
                    }

                    selector.SelectedItem = isBlankEpcSelected
                        ? BlankEpcOption
                        : string.IsNullOrWhiteSpace(selectedEpc)
                            ? UnboundEpcOption
                            : selector.Items
                                .OfType<string>()
                                .FirstOrDefault(item => string.Equals(item, selectedEpc, StringComparison.OrdinalIgnoreCase))
                                ?? UnboundEpcOption;
                }
                finally
                {
                    selector.EndUpdate();
                }
            }
        }

        private static string GetSelectedEpc(ComboBox selector)
        {
            var selectedItem = selector.SelectedItem as string;
            return string.Equals(selectedItem, UnboundEpcOption, StringComparison.Ordinal) ||
                   string.Equals(selectedItem, BlankEpcOption, StringComparison.Ordinal)
                ? string.Empty
                : selectedItem ?? string.Empty;
        }

        private static bool IsBlankEpcSelected(ComboBox selector) =>
            string.Equals(selector.SelectedItem as string, BlankEpcOption, StringComparison.Ordinal);

        private static string NormalizeEpc(string? epc) => epc?.Trim() ?? string.Empty;

        private ExperimentTagDefinition[] GetConfiguredTags() => _epcSelectors
            .Select((selector, index) => new ExperimentTagDefinition(
                $"F{index + 1}",
                GetSelectedEpc(selector),
                IsBlankEpcSelected(selector)))
            .ToArray();
        private ExperimentTagDefinition[] GetBoundTags() => GetConfiguredTags()
            .Where(tag => tag.IsBlankEpc || !string.IsNullOrWhiteSpace(tag.Epc))
            .ToArray();
        private void SetConfigurationEnabled(bool enabled)
        {
            _subjectIdBox.Enabled = enabled;
            _sessionIdBox.Enabled = enabled;
            _outputDirectoryBox.Enabled = enabled;
            _refreshEpcButton.Enabled = enabled;
            foreach (var selector in _epcSelectors) selector.Enabled = enabled;
        }

        private static Label CreateValueLabel() => new() { AutoSize = true, Font = new Font("Microsoft YaHei", 10, FontStyle.Bold), ForeColor = Color.FromArgb(31, 78, 121) };
        private static void AddStatus(TableLayoutPanel panel, int column, string caption, Label value)
        {
            var container = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill };
            container.Controls.Add(new Label { Text = caption, AutoSize = true, ForeColor = Color.DimGray });
            container.Controls.Add(value);
            panel.Controls.Add(container, column, 0);
        }
    }

    public sealed class ExperimentTagMonitorRow : INotifyPropertyChanged
    {
        private string _channel = string.Empty;
        private double _rssi = double.NaN;
        private int _readCount;
        private string _status = "未配置 EPC";
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Channel { get => _channel; set => SetField(ref _channel, value, nameof(Channel)); }
        public double Rssi { get => _rssi; set { if (SetField(ref _rssi, value, nameof(Rssi))) OnPropertyChanged(nameof(RssiDisplay)); } }
        public int ReadCount { get => _readCount; set => SetField(ref _readCount, value, nameof(ReadCount)); }
        public string Status { get => _status; set => SetField(ref _status, value, nameof(Status)); }
        public string RssiDisplay => double.IsNaN(Rssi) ? "—" : $"{Rssi:F1}";
        private bool SetField<T>(ref T field, T value, string propertyName)
        {
            if (Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }
        private void OnPropertyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
