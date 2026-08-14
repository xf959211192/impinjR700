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
        private readonly Func<IReadOnlyDictionary<string, LiveTagStatus>> _getLiveTagStatuses;
        private readonly Action<string> _appendLog;
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 100 };
        private readonly TextBox _subjectIdBox = new() { Text = "S01", Width = 100 };
        private readonly TextBox _sessionIdBox = new() { Text = "01", Width = 80 };
        private readonly TextBox _outputDirectoryBox = new() { Width = 470 };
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
        private readonly Label _instructionLabel = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Microsoft YaHei", 16, FontStyle.Bold), Dock = DockStyle.Fill };
        private readonly Label _remainingLabel = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Microsoft YaHei", 16), Dock = DockStyle.Fill };
        private readonly GestureDiagramControl _gestureDiagram = new() { Dock = DockStyle.Fill, BackColor = Color.White };
        private readonly Button _startButton = new() { Text = "开始实验", AutoSize = true };
        private readonly Button _pauseButton = new() { Text = "暂停", AutoSize = true, Enabled = false };
        private readonly Button _invalidateButton = new() { Text = "当前样本作废", AutoSize = true, Enabled = false };
        private readonly Button _recaptureButton = new() { Text = "重新采集", AutoSize = true, Enabled = false };
        private readonly Button _endButton = new() { Text = "结束实验", AutoSize = true, Enabled = false };
        private GestureExperimentSession? _session;
        private bool _waitingForTags;
        private bool _exporting;

        public GestureExperimentForm(
            Func<bool> isReaderConnected,
            Func<bool> ensureReading,
            Func<IReadOnlyDictionary<string, LiveTagStatus>> getLiveTagStatuses,
            Action<string> appendLog)
        {
            _isReaderConnected = isReaderConnected;
            _ensureReading = ensureReading;
            _getLiveTagStatuses = getLiveTagStatuses;
            _appendLog = appendLog;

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
            FormClosed += (_, _) => _timer.Stop();
            _timer.Start();
            RefreshLiveStatus();
        }

        /// <summary>
        /// 由读写器回调线程调用，直接交给线程安全的实验会话保存原始记录。
        /// </summary>
        public void CaptureRawRead(DateTime timestamp, string epc, double rssi, ushort antenna)
        {
            _session?.CaptureRawRead(timestamp, epc, rssi, antenna);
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
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 48));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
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
            presentation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            presentation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            presentation.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            presentation.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            presentation.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            presentation.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _phaseLabel.Text = "请扫描并绑定 F1～F5 的已读 EPC 后开始实验";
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
            buttons.Controls.AddRange(new Control[] { _startButton, _pauseButton, _invalidateButton, _recaptureButton, _endButton });
            root.Controls.Add(buttons, 0, 4);
            _startButton.Click += (_, _) => StartExperiment();
            _refreshEpcButton.Click += (_, _) => StartEpcDiscovery();
            _pauseButton.Click += (_, _) => TogglePause();
            _invalidateButton.Click += (_, _) => InvalidateCurrentTrial();
            _recaptureButton.Click += (_, _) => RequestRecapture();
            _endButton.Click += async (_, _) => await EndAndExportAsync(manualEnd: true);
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

            try
            {
                var tags = GetConfiguredTags();
                _session = new GestureExperimentSession(_subjectIdBox.Text, _sessionIdBox.Text, tags, GestureExperimentPlan.Create());
            }
            catch (Exception exception)
            {
                MessageBox.Show(this, exception.Message, "实验配置无效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (!_isReaderConnected())
            {
                _session = null;
                MessageBox.Show(this, "请先在主窗口连接 RFID 读写器。", "读写器未连接", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (!_ensureReading())
            {
                _session = null;
                MessageBox.Show(this, "无法启动 RFID 读取，请检查读写器和天线配置。", "无法启动读取", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            SetConfigurationEnabled(false);
            _startButton.Enabled = false;
            _pauseButton.Enabled = true;
            _invalidateButton.Enabled = true;
            _recaptureButton.Enabled = true;
            _endButton.Enabled = true;
            _waitingForTags = true;
            _timer.Start();
            _phaseLabel.Text = "正在检查 5 个标签是否在线…";
            _instructionLabel.Text = "请保持 5 个实验标签位于读写范围内";
            _appendLog("手势实验已启动，等待 5/5 标签在线。");
        }

        private void StartEpcDiscovery()
        {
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
                if (AreAllExperimentTagsOnline(now))
                {
                    _waitingForTags = false;
                    _session.Begin(now);
                    _appendLog("5/5 实验标签在线，开始第一个手势倒计时。");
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
            _rfidStatusLabel.Text = _isReaderConnected() ? "已连接" : "未连接";
            _rfidStatusLabel.ForeColor = _isReaderConnected() ? Color.DarkGreen : Color.DarkRed;
            var statusByEpc = _getLiveTagStatuses();
            var now = DateTime.Now;
            RefreshEpcSelectors(statusByEpc, now);
            var definitions = GetConfiguredTags();
            while (_tagRows.Count < definitions.Length)
            {
                _tagRows.Add(new ExperimentTagMonitorRow());
            }

            for (var index = 0; index < definitions.Length; index++)
            {
                var definition = definitions[index];
                var row = _tagRows[index];
                row.Channel = definition.Channel;
                if (!string.IsNullOrWhiteSpace(definition.Epc) && statusByEpc.TryGetValue(definition.Epc, out var status))
                {
                    row.Rssi = status.Rssi;
                    row.ReadCount = status.ReadCount;
                    row.Status = IsOnline(status.LastSeen, now) ? "正常" : "未读取";
                }
                else
                {
                    row.Rssi = double.NaN;
                    row.ReadCount = 0;
                    row.Status = string.IsNullOrWhiteSpace(definition.Epc) ? "待绑定" : "未读取";
                }
            }

            _tagOnlineLabel.Text = $"{_tagRows.Count(item => item.Status == "正常")} / 5";
            _tagGrid.Refresh();
            _experimentLabel.Text = _session == null ? "未开始" : $"{_session.SubjectId}-{_session.SessionId}";
            _progressLabel.Text = _session == null ? "0 / 180" : $"{_session.CompletedPlannedTrialCount} / 180";
        }

        private void UpdatePresentation(DateTime now)
        {
            if (_session == null)
            {
                return;
            }

            if (_waitingForTags)
            {
                _phaseLabel.Text = "正在检查 5 个标签是否在线…";
                _gestureLabel.Text = "";
                _gestureDiagram.Gesture = -1;
                _instructionLabel.Text = "请保持 5 个实验标签位于读写范围内";
                _remainingLabel.Text = "";
                return;
            }

            var phase = _session.Phase;
            var gesture = _session.CurrentGesture;
            _gestureDiagram.Gesture = gesture;
            _gestureLabel.Text = gesture >= 0 ? gesture.ToString() : "";
            switch (phase)
            {
                case GestureExperimentPhase.Countdown:
                    _phaseLabel.Text = $"下一手势 = 手势 {gesture}";
                    _instructionLabel.Text = $"请准备手势 {gesture}";
                    _remainingLabel.Text = $"倒计时 {_session.GetPhaseRemaining(now).TotalSeconds:F1} s";
                    break;
                case GestureExperimentPhase.Recording:
                    _phaseLabel.Text = $"正在采集：手势 {gesture}";
                    _instructionLabel.Text = $"请保持手势 {gesture}";
                    _remainingLabel.Text = $"剩余 {_session.GetPhaseRemaining(now).TotalSeconds:F1} s（有效分析区间 1～4 s）";
                    break;
                case GestureExperimentPhase.Resting:
                    _phaseLabel.Text = "当前试次已结束";
                    _instructionLabel.Text = "请放松并恢复初始姿态";
                    _remainingLabel.Text = $"休息 {_session.GetPhaseRemaining(now).TotalSeconds:F1} s";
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
            }
        }

        private bool AreAllExperimentTagsOnline(DateTime now) => _tagRows.Count == 5 && _tagRows.All(item => item.Status == "正常") && _isReaderConnected();
        private static bool IsOnline(DateTime lastSeen, DateTime now) => lastSeen != DateTime.MinValue && now - lastSeen <= TimeSpan.FromSeconds(3);
        private void RefreshEpcSelectors(IReadOnlyDictionary<string, LiveTagStatus> statusByEpc, DateTime now)
        {
            var newlyObservedEpcs = statusByEpc
                .Where(item => IsOnline(item.Value.LastSeen, now))
                .Select(item => item.Key)
                .ToArray();

            var hasNewEpc = false;
            foreach (var epc in newlyObservedEpcs)
            {
                hasNewEpc |= _discoveredEpcs.Add(epc);
            }

            if (!hasNewEpc && _epcSelectors.All(selector => selector.Items.Count > 0))
            {
                return;
            }

            var observedEpcs = _discoveredEpcs
                .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (var selector in _epcSelectors)
            {
                var selectedEpc = selector.SelectedItem as string ?? string.Empty;
                selector.BeginUpdate();
                try
                {
                    selector.Items.Clear();
                    selector.Items.Add(string.Empty);
                    foreach (var epc in observedEpcs)
                    {
                        selector.Items.Add(epc);
                    }

                    if (!string.IsNullOrWhiteSpace(selectedEpc) &&
                        !observedEpcs.Contains(selectedEpc, StringComparer.OrdinalIgnoreCase))
                    {
                        selector.Items.Add(selectedEpc);
                    }

                    selector.SelectedItem = selector.Items
                        .OfType<string>()
                        .FirstOrDefault(item => string.Equals(item, selectedEpc, StringComparison.OrdinalIgnoreCase))
                        ?? string.Empty;
                }
                finally
                {
                    selector.EndUpdate();
                }
            }
        }

        private ExperimentTagDefinition[] GetConfiguredTags() => _epcSelectors
            .Select((selector, index) => new ExperimentTagDefinition($"F{index + 1}", selector.SelectedItem as string ?? string.Empty))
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

    public sealed class GestureDiagramControl : Control
    {
        private int _gesture = -1;
        public int Gesture
        {
            get => _gesture;
            set { _gesture = value; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var bounds = ClientRectangle;
            using var border = new Pen(Color.FromArgb(91, 155, 213), 2);
            using var fill = new SolidBrush(Color.FromArgb(221, 235, 247));
            using var textBrush = new SolidBrush(Color.FromArgb(31, 78, 121));
            e.Graphics.DrawRectangle(border, 1, 1, Math.Max(0, bounds.Width - 2), Math.Max(0, bounds.Height - 2));
            if (_gesture is < 0 or > 5)
            {
                e.Graphics.DrawString("手势示意", Font, textBrush, bounds, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
                return;
            }

            var palmWidth = Math.Min(100, Math.Max(50, bounds.Width / 3));
            var palmHeight = Math.Min(88, Math.Max(42, bounds.Height / 3));
            var palmX = bounds.Left + (bounds.Width - palmWidth) / 2;
            var palmY = bounds.Top + bounds.Height / 2 - palmHeight / 5;
            e.Graphics.FillRoundedRectangle(fill, new Rectangle(palmX, palmY, palmWidth, palmHeight), 14);
            e.Graphics.DrawRoundedRectangle(border, new Rectangle(palmX, palmY, palmWidth, palmHeight), 14);
            var raised = _gesture;
            for (var finger = 0; finger < 5; finger++)
            {
                var fingerWidth = Math.Max(9, palmWidth / 7);
                var fingerX = palmX + (finger + 1) * palmWidth / 6 - fingerWidth / 2;
                var fingerHeight = finger < raised ? palmHeight : Math.Max(14, palmHeight / 4);
                var fingerY = palmY - fingerHeight + 5;
                var rectangle = new Rectangle(fingerX, fingerY, fingerWidth, fingerHeight);
                e.Graphics.FillRoundedRectangle(fill, rectangle, fingerWidth / 2);
                e.Graphics.DrawRoundedRectangle(border, rectangle, fingerWidth / 2);
            }

            e.Graphics.DrawString($"手势 {_gesture}", Font, textBrush, new Rectangle(bounds.Left, palmY + palmHeight + 4, bounds.Width, 24), new StringFormat { Alignment = StringAlignment.Center });
        }
    }

    internal static class GestureDiagramGraphicsExtensions
    {
        public static void FillRoundedRectangle(this Graphics graphics, Brush brush, Rectangle rectangle, int radius)
        {
            using var path = CreateRoundedRectanglePath(rectangle, radius);
            graphics.FillPath(brush, path);
        }

        public static void DrawRoundedRectangle(this Graphics graphics, Pen pen, Rectangle rectangle, int radius)
        {
            using var path = CreateRoundedRectanglePath(rectangle, radius);
            graphics.DrawPath(pen, path);
        }

        private static System.Drawing.Drawing2D.GraphicsPath CreateRoundedRectanglePath(Rectangle rectangle, int radius)
        {
            var diameter = Math.Max(1, radius * 2);
            var path = new System.Drawing.Drawing2D.GraphicsPath();
            path.AddArc(rectangle.Left, rectangle.Top, diameter, diameter, 180, 90);
            path.AddArc(rectangle.Right - diameter, rectangle.Top, diameter, diameter, 270, 90);
            path.AddArc(rectangle.Right - diameter, rectangle.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(rectangle.Left, rectangle.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
