namespace ImpinjR700
{
    internal sealed class EpcWriteDialog : Form
    {
        private readonly Func<ushort, Task<EpcWriteTarget>> _scan;
        private readonly Func<ushort, EpcWriteTarget, EpcWriteRequest, Task> _write;
        private readonly ComboBox _antenna = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
        private readonly TextBox _oldEpc = new() { ReadOnly = true, Dock = DockStyle.Fill };
        private readonly TextBox _tid = new() { ReadOnly = true, Dock = DockStyle.Fill };
        private readonly TextBox _newEpc = new() { Dock = DockStyle.Fill, MaxLength = 160 };
        private readonly TextBox _password = new() { UseSystemPasswordChar = true, Width = 140, MaxLength = 16 };
        private readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, MinimumSize = new Size(0, 64) };
        private readonly Button _scanButton = new() { Text = "扫描标签", AutoSize = true };
        private readonly Button _writeButton = new() { Text = "写入并校验", AutoSize = true };
        private readonly Button _close = new() { Text = "关闭", AutoSize = true, DialogResult = DialogResult.Cancel };
        private EpcWriteTarget? _target;
        private bool _busy;
        private bool _readerNeedsReconnect;

        public EpcWriteDialog(ushort preferredAntenna, Func<ushort, Task<EpcWriteTarget>> scan,
            Func<ushort, EpcWriteTarget, EpcWriteRequest, Task> write)
        {
            _scan = scan;
            _write = write;
            Text = "写入标签 EPC";
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;
            ClientSize = new Size(610, 305);
            CancelButton = _close;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(15) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.Controls.Add(new Label
            {
                Text = "只在天线范围内放一张目标标签，扫描确认后写入等长度的新 EPC。",
                AutoSize = true,
                Margin = new Padding(3, 3, 3, 12)
            }, 0, 0);
            layout.SetColumnSpan(layout.Controls[0], 2);
            for (ushort port = 1; port <= 4; port++)
            {
                _antenna.Items.Add(port);
            }
            _antenna.SelectedItem = preferredAntenna is >= 1 and <= 4 ? preferredAntenna : (ushort)1;
            var antennaRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
            antennaRow.Controls.Add(_antenna);
            antennaRow.Controls.Add(_scanButton);
            AddField(layout, 1, "天线端口", antennaRow);
            AddField(layout, 2, "原 EPC", _oldEpc);
            AddField(layout, 3, "序列化 TID", _tid);
            AddField(layout, 4, "新 EPC", _newEpc);
            AddField(layout, 5, "访问密码（可选）", _password);
            layout.Controls.Add(_status, 0, 6);
            layout.SetColumnSpan(_status, 2);
            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false
            };
            actions.Controls.Add(_close);
            actions.Controls.Add(_writeButton);
            layout.Controls.Add(actions, 0, 7);
            layout.SetColumnSpan(actions, 2);
            Controls.Add(layout);

            FormClosing += (_, args) => args.Cancel = _busy;
            _antenna.SelectedIndexChanged += (_, _) => ResetTarget();
            _newEpc.TextChanged += (_, _) => UpdateControls();
            _scanButton.Click += async (_, _) => await ScanAsync();
            _writeButton.Click += async (_, _) => await WriteAsync();
            ResetTarget();
        }

        private static void AddField(TableLayoutPanel layout, int row, string label, Control field)
        {
            layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            layout.Controls.Add(field, 1, row);
        }

        private void ResetTarget()
        {
            _target = null;
            _oldEpc.Clear();
            _tid.Clear();
            _status.Text = "请选择天线端口，点击「扫描标签」。";
            UpdateControls();
        }

        private void UpdateControls()
        {
            var available = !_busy && !_readerNeedsReconnect;
            _antenna.Enabled = available;
            _scanButton.Enabled = available;
            _newEpc.Enabled = available && _target.HasValue;
            _password.Enabled = _newEpc.Enabled;
            _writeButton.Enabled = _newEpc.Enabled && !string.IsNullOrWhiteSpace(_newEpc.Text);
            _close.Enabled = !_busy;
        }

        private async Task ScanAsync()
        {
            ResetTarget();
            var antenna = (ushort)_antenna.SelectedItem!;
            _busy = true;
            _status.Text = $"正在扫描天线 {antenna}…";
            UpdateControls();
            try
            {
                var target = await _scan(antenna);
                _target = target;
                _oldEpc.Text = target.Epc;
                _tid.Text = target.Tid ?? "未读到完整序列化 TID，按原 EPC 定位";
                _status.Text = $"已读到目标标签。新 EPC 需输入 {target.Epc.Length} 个十六进制字符。";
            }
            catch (Exception ex)
            {
                ShowOperationError(ex);
            }
            finally
            {
                _busy = false;
                UpdateControls();
                if (_target.HasValue)
                {
                    _newEpc.Focus();
                    _newEpc.SelectAll();
                }
            }
        }

        private async Task WriteAsync()
        {
            if (_target is not { } target)
            {
                return;
            }

            EpcWriteRequest request;
            try
            {
                request = EpcWriter.ParseRequest(target, _newEpc.Text, _password.Text);
            }
            catch (ArgumentException ex)
            {
                _status.Text = ex.Message;
                return;
            }

            var antenna = (ushort)_antenna.SelectedItem!;
            if (MessageBox.Show(this, $"天线 {antenna}\n原 EPC：{target.Epc}\n新 EPC：{request.Epc}\n\n确认写入实体标签？",
                    "确认写入 EPC", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }

            _busy = true;
            _target = null;
            _password.Clear();
            _status.Text = "正在复扫、写入并回读校验…";
            UpdateControls();
            try
            {
                await _write(antenna, target, request);
                _oldEpc.Text = request.Epc;
                _newEpc.Clear();
                _status.Text = $"写入并回读校验成功：{request.Epc}";
            }
            catch (Exception ex)
            {
                _oldEpc.Clear();
                _tid.Clear();
                ShowOperationError(ex);
            }
            finally
            {
                _busy = false;
                UpdateControls();
            }
        }

        private void ShowOperationError(Exception ex)
        {
            _readerNeedsReconnect = ex is EpcReaderCleanupException;
            _status.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "写入标签 EPC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
