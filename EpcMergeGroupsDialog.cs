namespace ImpinjR700
{
    internal sealed class EpcMergeGroupsDialog : Form
    {
        private readonly ListBox _groups = new()
        {
            Dock = DockStyle.Fill,
            HorizontalScrollbar = true,
            IntegralHeight = false
        };
        private readonly ListBox _members = new()
        {
            Dock = DockStyle.Fill,
            HorizontalScrollbar = true,
            IntegralHeight = false
        };

        public EpcMergeGroupsDialog(EpcMergeMap merges, string? selectedEpc)
        {
            Text = "查看 EPC 合并组";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(720, 370);
            MinimumSize = new Size(620, 280);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Padding = new Padding(12) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            var representatives = merges.Representatives.Order(StringComparer.Ordinal).ToArray();
            layout.Controls.Add(new Label { Text = $"代表 EPC（{representatives.Length} 组）", AutoSize = true }, 0, 0);
            layout.Controls.Add(new Label { Text = "成员 EPC", AutoSize = true }, 1, 0);
            layout.Controls.Add(_groups, 0, 1);
            layout.Controls.Add(_members, 1, 1);
            var close = new Button { Text = "关闭", AutoSize = true, Anchor = AnchorStyles.Right, DialogResult = DialogResult.Cancel };
            layout.Controls.Add(close, 1, 2);
            CancelButton = close;

            _groups.Items.AddRange(representatives.Cast<object>().ToArray());
            _groups.SelectedIndexChanged += (_, _) =>
            {
                _members.Items.Clear();
                if (_groups.SelectedItem is string representative)
                {
                    _members.Items.AddRange(merges.GetMembers(representative).Select(epc =>
                        epc.Length == 0 ? "（空白 EPC 标签）" :
                        epc == representative ? $"{epc}（代表）" : epc).Cast<object>().ToArray());
                }
            };

            if (representatives.Length == 0)
            {
                _members.Items.Add("暂无已保存的合并组。");
            }
            else
            {
                var preferred = selectedEpc == null ? -1 : Array.IndexOf(representatives, merges.Resolve(selectedEpc));
                _groups.SelectedIndex = Math.Max(0, preferred);
            }
        }
    }
}
