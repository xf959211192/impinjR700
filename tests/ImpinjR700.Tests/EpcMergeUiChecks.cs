using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using ImpinjR700;

internal static class EpcMergeUiChecks
{
    public static void Run(string configPath)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                RunFormScenario(configPath);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(15)))
        {
            throw new TimeoutException("验证标签合并界面超时。");
        }
        if (failure != null)
        {
            throw new InvalidOperationException("标签合并界面验证失败。", failure);
        }
    }

    private static void RunFormScenario(string configPath)
    {
        const string epcA = "E200 448C 5534 420A 6420 6F2C";
        const string epcB = "E200 448C 5534 420A 6620 6F2C";
        const BindingFlags instanceFlags = BindingFlags.Instance | BindingFlags.NonPublic;
        var formType = typeof(Form1);
        var batchMethod = formType.GetMethod("ProcessPendingTagBatch", instanceFlags)!;
        var itemType = formType.GetNestedType("PendingTagReportItem", BindingFlags.NonPublic)!;
        var timestamp = DateTime.Now;

        using var form = new Form1(configPath);
        _ = form.Handle;
        var list = (CheckedListBox)formType.GetField("checkedListEpcSelection", instanceFlags)!.GetValue(form)!;
        var index = (IDictionary)formType.GetField("_tagIndex", instanceFlags)!.GetValue(form)!;
        var history = (IList)formType.GetField("_readHistoryBinding", instanceFlags)!.GetValue(form)!;

        void AddReads(params (string Epc, ushort Port)[] reads)
        {
            var batch = Array.CreateInstance(itemType, reads.Length);
            for (var i = 0; i < reads.Length; i++)
            {
                var (epc, port) = reads[i];
                batch.SetValue(Activator.CreateInstance(itemType, epc, port, -48d, 0.5d,
                    (ushort)1, timestamp, timestamp.AddMilliseconds(i)), i);
            }
            batchMethod.Invoke(form, new object[] { batch });
            timestamp = timestamp.AddSeconds(1);
        }

        EpcMergeMap Choose(bool merge, bool cancel = false)
        {
            var current = (EpcMergeMap)formType.GetField("_epcMerges", instanceFlags)!.GetValue(form)!;
            var observed = (System.Collections.Generic.HashSet<string>)formType.GetField("_observedRawEpcs", instanceFlags)!.GetValue(form)!;
            using var dialog = new EpcMergeDialog(current, observed);
            var dialogType = typeof(EpcMergeDialog);
            var tags = (CheckedListBox)dialogType.GetField("_tags", instanceFlags)!.GetValue(dialog)!;
            tags.SetItemChecked(tags.Items.IndexOf(epcA), true);
            if (merge)
            {
                tags.SetItemChecked(tags.Items.IndexOf(epcB), true);
            }
            if (cancel)
            {
                dialog.DialogResult = DialogResult.Cancel;
                Check(ReferenceEquals(current, dialog.Result), "取消选标签不应修改合并规则");
                return dialog.Result;
            }

            var button = (Button)dialogType.GetField(merge ? "_merge" : "_unmerge", instanceFlags)!.GetValue(dialog)!;
            Check(button.Enabled, "选择有效标签后操作应可用");
            typeof(Control).GetMethod("OnClick", instanceFlags)!.Invoke(button, new object[] { EventArgs.Empty });
            Check(dialog.DialogResult == DialogResult.OK, "确认操作应返回更新后的合并规则");
            return dialog.Result;
        }

        void Commit(EpcMergeMap next)
        {
            formType.GetMethod("CommitEpcMerges", instanceFlags)!.Invoke(form, new object[] { next });
        }

        AddReads((epcA, 1), (epcB, 1));
        var filterToggle = (CheckBox)formType.GetField("checkPlotSelectionOnly", instanceFlags)!.GetValue(form)!;
        filterToggle.Checked = true;
        var checkedBefore = list.CheckedItems.Count;
        Choose(merge: true, cancel: true);
        Check(index.Count == 2 && list.CheckedItems.Count == checkedBefore && history.Count == 2,
            "启用筛选时，合并窗口的勾选和取消不得改变筛选或已有历史");
        Commit(Choose(merge: true));

        Check(index.Count == 1 && index.Contains(epcA) && list.Items.Count == 1, "合并应立即将两个 EPC 变为一项");
        Check(list.GetItemText(list.Items[0])?.Contains("已合并 2 个") == true, "合并列表应标注成员数量");

        AddReads((epcB, 1), (epcB, 2));
        Check(history.Count == 4 && history.Cast<object>().All(row => ReadField(row, "Epc").Equals(epcA)),
            "现有和新增样本都应使用代表 EPC");
        Check(history.Cast<object>().Count(row => ReadField(row, "RawEpc").Equals(epcB)) == 3 &&
            history.Cast<object>().Select(row => ReadField(row, "AntennaPort")).Distinct().Count() == 2,
            "合并应保留原始 EPC 和天线端口");
        Check((int)ReadField(index[epcA]!, "ReadCount") == 4, "同组成员的逐条读取次数应汇总");
        var latestBySeries = (IDictionary)formType.GetField("_latestRecordByPlotSeries", instanceFlags)!.GetValue(form)!;
        Check(latestBySeries.Count == 2 && latestBySeries.Keys.Cast<object>().All(key => ReadField(key, "Epc").Equals(epcA)),
            "合并后同端口的成员应共用曲线，不同端口各自保留");

        using var reopened = new Form1(configPath);
        var reopenedList = (CheckedListBox)formType.GetField("checkedListEpcSelection", instanceFlags)!.GetValue(reopened)!;
        Check(reopenedList.Items.Count == 0, "重新打开时，未读到的合并组不应占用筛选列表");
        var savedMerges = (EpcMergeMap)formType.GetField("_epcMerges", instanceFlags)!.GetValue(reopened)!;
        using var viewer = new EpcMergeGroupsDialog(savedMerges, epcB);
        var memberList = (ListBox)typeof(EpcMergeGroupsDialog).GetField("_members", instanceFlags)!.GetValue(viewer)!;
        Check(memberList.Items.Cast<string>().SequenceEqual(new[] { $"{epcA}（代表）", epcB }),
            "重启后未重新读到标签时，查看窗口也应列出代表 EPC 和全部成员");

        Commit(Choose(merge: false));
        Check(index.Count == 2 && list.Items.Count == 2 && history.Count == 4 &&
            history.Cast<object>().All(row => Equals(ReadField(row, "Epc"), ReadField(row, "RawEpc"))),
            "取消合并应恢复各成员及所有已保留的样本");

        list.SetItemChecked(list.Items.IndexOf(epcB), true);
        formType.GetMethod("OnEpcSelectionCriteriaChanged", instanceFlags)!.Invoke(form, null);
        AddReads((epcA, 1));
        Check(history.Count == 3 && history.Cast<object>().All(row => ReadField(row, "Epc").Equals(epcB)),
            "白名单应继续执行原有筛选规则");
        var mergedUnderFilter = Choose(merge: true);
        Check(list.CheckedItems.Count == 1 && Equals(list.CheckedItems[0], epcB) && history.Count == 3,
            "合并前的勾选应保留原有筛选状态");
        Commit(mergedUnderFilter);
        Check(list.CheckedItems.Count == 1 && Equals(list.CheckedItems[0], epcA) && history.Count == 3,
            "合并后代表 EPC 应继承已选成员的筛选状态");

        const string epcC = "E200 448C 5534 420A 6000 0000";
        const string epcD = "E200 448C 5534 420A 6000 0001";
        var clear = formType.GetMethod("ClearTagData", instanceFlags)!;
        var filterMode = (ComboBox)formType.GetField("_comboEpcFilterMode", instanceFlags)!.GetValue(form)!;
        var filterChanged = formType.GetMethod("OnEpcSelectionCriteriaChanged", instanceFlags)!;

        AddReads((epcC, 1), (epcD, 1));
        Check(list.Items.Contains(epcC) && list.Items.Contains(epcD) && history.Count == 3,
            "白名单之外的标签应显示在候选列表，同时读数仍受筛选");
        clear.Invoke(form, new object[] { "清空记录" });
        Check(history.Count == 0 && index.Count == 0 && filterToggle.Checked && filterMode.SelectedIndex == 0 &&
            list.Items.Count == 1 && list.GetItemChecked(0) && Equals(list.Items[0], epcA),
            "白名单清空应保留勾选的合并组与筛选状态，只移除未勾选项");
        AddReads((epcB, 1), (epcC, 1));
        Check(list.Items.Contains(epcC) && !list.GetItemChecked(list.Items.IndexOf(epcC)) && history.Count == 1 &&
            ReadField(history[0]!, "Epc").Equals(epcA), "白名单重读应沿用保留的筛选规则");

        filterMode.SelectedIndex = 1;
        list.SetItemChecked(list.Items.IndexOf(epcA), false);
        list.SetItemChecked(list.Items.IndexOf(epcC), true);
        filterChanged.Invoke(form, null);
        clear.Invoke(form, new object[] { "准备开始新一轮读取" });
        Check(history.Count == 0 && filterToggle.Checked && filterMode.SelectedIndex == 1 &&
            list.Items.Count == 1 && list.GetItemChecked(0) && Equals(list.Items[0], epcC),
            "新一轮读取应保留黑名单，未勾选的合并组也要从候选列表清除");
        AddReads((epcC, 1), (epcB, 1));
        Check(history.Count == 1 && ReadField(history[0]!, "Epc").Equals(epcA) &&
            list.Items.Contains(epcA) && !list.GetItemChecked(list.Items.IndexOf(epcA)),
            "未勾选的合并组重读任一成员后应恢复，黑名单仍须挡住已勾选标签");
    }

    private static object ReadField(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value)!;

    private static void Check(bool success, string message)
    {
        if (!success)
        {
            throw new InvalidOperationException(message);
        }
    }
}
