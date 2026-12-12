namespace ImpinjR700
{
    internal sealed class EpcMergeDialog : Form
    {
        private readonly EpcMergeMap _current;
        private readonly CheckedListBox _tags = new()
        {
            CheckOnClick = true,
            Dock = DockStyle.Fill,
            FormattingEnabled = true,
            HorizontalScrollbar = true,
            IntegralHeight = false
        };
        private readonly ComboBox _representative = new()
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FormattingEnabled = true,
            Width = 360
        };
        private readonly Button _merge = new() { Text = "合并所选", AutoSize = true };
        private readonly Button _unmerge = new() { Text = "拆分所选组", AutoSize = true };

        public EpcMergeDialog(EpcMergeMap current, IEnumerable<string> observedEpcs)
        {
            _current = current;
            Result = current;
            Text = "管理 EPC 合并";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(640, 390);
            MinimumSize = new Size(550, 300);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(14) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            layout.Controls.Add(new Label
            {
                Text = "勾选要合并的标签，或勾选已有合并组进行拆分。",
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 8)
            }, 0, 0);
            layout.Controls.Add(_tags, 0, 1);
            var selectionRow = CreateRow();
            selectionRow.Controls.Add(new Label { Text = "代表 EPC", AutoSize = true, Margin = new Padding(3, 8, 8, 0) });
            selectionRow.Controls.Add(_representative);
            layout.Controls.Add(selectionRow, 0, 2);

            var actions = CreateRow();
            actions.FlowDirection = FlowDirection.RightToLeft;
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            actions.Controls.Add(cancel);
            actions.Controls.Add(_unmerge);
            actions.Controls.Add(_merge);
            layout.Controls.Add(actions, 0, 3);
            CancelButton = cancel;

            _tags.Format += (_, args) =>
            {
                if (args.ListItem is string epc)
                {
                    var members = _current.GetMembers(epc).Skip(1).Select(FormatEpc).ToArray();
                    args.Value = members.Length == 0 ? FormatEpc(epc)
                        : $"{FormatEpc(epc)}（合并组，含 {string.Join("、", members)}）";
                }
            };
            _tags.Items.AddRange(observedEpcs.Select(_current.Resolve)
                .Union(_current.Representatives, StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)
                .Cast<object>().ToArray());
            _tags.ItemCheck += (_, args) => UpdateActions(SelectionAfterCheck(args));
            _representative.SelectedIndexChanged += (_, _) => _merge.Enabled = _representative.SelectedItem != null;
            _merge.Click += (_, _) => Confirm(_current.Merge(_tags.CheckedItems.Cast<string>(), _representative.SelectedItem as string));
            _unmerge.Click += (_, _) => Confirm(_current.Unmerge(_tags.CheckedItems.Cast<string>()));
            UpdateActions(Array.Empty<string>());
        }

        public EpcMergeMap Result { get; private set; }

        private static FlowLayoutPanel CreateRow() => new()
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(0, 8, 0, 0)
        };

        private static string FormatEpc(string epc) => epc.Length == 0 ? "（空白 EPC 标签）" : epc;

        private string[] SelectionAfterCheck(ItemCheckEventArgs args) => _tags.Items.Cast<string>()
            .Where((_, index) => index == args.Index ? args.NewValue == CheckState.Checked : _tags.GetItemChecked(index))
            .ToArray();

        private void UpdateActions(string[] selected)
        {
            var previous = _representative.SelectedItem;
            _representative.Items.Clear();
            _representative.Items.AddRange(selected.Where(epc => epc.Length > 0).Cast<object>().ToArray());
            _representative.Enabled = selected.Length >= 2 && _representative.Items.Count > 0;
            if (_representative.Enabled)
            {
                _representative.SelectedIndex = previous != null && _representative.Items.Contains(previous)
                    ? _representative.Items.IndexOf(previous)
                    : 0;
            }
            _merge.Enabled = _representative.SelectedItem != null;
            _unmerge.Enabled = selected.Any(epc => _current.GetMemberCount(epc) > 1);
        }

        private void Confirm(EpcMergeMap next)
        {
            if (!ReferenceEquals(next, _current))
            {
                Result = next;
                DialogResult = DialogResult.OK;
            }
        }
    }
}
