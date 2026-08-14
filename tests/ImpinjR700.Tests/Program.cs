using System;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using ImpinjR700;

var assembly = typeof(Form1).Assembly;
var layoutType = assembly.GetType("ImpinjR700.PlotSplitLayout")
    ?? throw new InvalidOperationException("缺少 PlotSplitLayout 类型。");

var getOrderedEpcs = layoutType.GetMethod("GetOrderedEpcs", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
    ?? throw new InvalidOperationException("缺少 GetOrderedEpcs 方法。");
var getSubplotHeight = layoutType.GetMethod("GetSubplotHeight", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
    ?? throw new InvalidOperationException("缺少 GetSubplotHeight 方法。");
var canScrollToGridRow = typeof(Form1).GetMethod("CanScrollToGridRow", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
    ?? throw new InvalidOperationException("缺少 CanScrollToGridRow 方法。");
var getFullscreenPlotTitle = typeof(Form1).GetMethod("GetFullscreenPlotTitle", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
    ?? throw new InvalidOperationException("缺少 GetFullscreenPlotTitle 方法。");
var plotValueKindType = typeof(Form1).GetNestedType("PlotValueKind", BindingFlags.NonPublic)
    ?? throw new InvalidOperationException("缺少 PlotValueKind 类型。");
var shouldAppendReadHistoryRecord = typeof(Form1).GetMethod("ShouldAppendReadHistoryRecord", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
    ?? throw new InvalidOperationException("缺少 ShouldAppendReadHistoryRecord 方法。");

var epcs = (string[])getOrderedEpcs.Invoke(null, new object[]
{
    new[] { "EPC-B", "", "EPC-A", "EPC-B", "EPC-C" }
})!;

AssertEqual(3, epcs.Length, "应去重并排除空 EPC");
AssertEqual("EPC-A", epcs[0], "EPC 应按序显示");
AssertEqual("EPC-B", epcs[1], "EPC 应按序显示");
AssertEqual("EPC-C", epcs[2], "EPC 应按序显示");

AssertEqual(180, (int)getSubplotHeight.Invoke(null, new object[] { 0 })!, "子图高度下限");
AssertEqual(180, (int)getSubplotHeight.Invoke(null, new object[] { 1 })!, "单图高度");
AssertEqual(540, (int)getSubplotHeight.Invoke(null, new object[] { 3 })!, "多图高度");

AssertEqual(false, (bool)canScrollToGridRow.Invoke(null, new object[] { 1, 0, 0 })!, "无可显示行空间时不应滚动表格");
AssertEqual(true, (bool)canScrollToGridRow.Invoke(null, new object[] { 3, 2, 1 })!, "目标行存在且有可显示行空间时允许滚动表格");
AssertEqual(false, (bool)canScrollToGridRow.Invoke(null, new object[] { 3, 3, 1 })!, "目标行越界时不应滚动表格");

AssertEqual("RSSI 曲线窗口", (string)getFullscreenPlotTitle.Invoke(null, new[] { Enum.Parse(plotValueKindType, "Rssi") })!, "RSSI 页应打开 RSSI 单独窗口标题");
AssertEqual("最大 RSSI 曲线窗口", (string)getFullscreenPlotTitle.Invoke(null, new[] { Enum.Parse(plotValueKindType, "MaxRssi") })!, "最大 RSSI 页应打开最大 RSSI 单独窗口标题");
AssertEqual("相位曲线窗口", (string)getFullscreenPlotTitle.Invoke(null, new[] { Enum.Parse(plotValueKindType, "Phase") })!, "相位页应打开相位单独窗口标题");

var earlier = new DateTime(2026, 5, 15, 10, 0, 0, DateTimeKind.Local);
var later = earlier.AddSeconds(1);
AssertEqual(true, (bool)shouldAppendReadHistoryRecord.Invoke(null, new object[] { false, later, earlier })!, "升序历史中新记录晚于末尾时应快速追加");
AssertEqual(false, (bool)shouldAppendReadHistoryRecord.Invoke(null, new object[] { false, earlier, later })!, "升序历史中新记录早于末尾时应保持插入定位");
AssertEqual(true, (bool)shouldAppendReadHistoryRecord.Invoke(null, new object[] { true, earlier, later })!, "降序历史中新记录早于末尾时应快速追加");
AssertEqual(false, (bool)shouldAppendReadHistoryRecord.Invoke(null, new object[] { true, later, earlier })!, "降序历史中新记录晚于末尾时应保持插入定位");

var pauseState = new ReadSessionState();
AssertEqual(true, pauseState.Start(), "首次开始读取应清空旧记录");
AssertEqual(true, pauseState.Pause(), "读取中应允许暂停");
AssertEqual(false, pauseState.Start(), "暂停后再次开始应保留之前记录");
AssertEqual(true, pauseState.Stop(), "读取中应允许停止");
AssertEqual(true, pauseState.Start(), "停止后再次开始应进入新一轮读取并清空记录");

var baseTime = new DateTime(2026, 5, 15, 10, 0, 0, DateTimeKind.Local);
AssertEqual("0.000", ExportRelativeTimeFormatter.FormatSeconds(baseTime, baseTime), "首条导出记录相对时间应为 0 秒");
AssertEqual("1.250", ExportRelativeTimeFormatter.FormatSeconds(baseTime.AddMilliseconds(1250), baseTime), "相对时间应保留毫秒精度");
AssertEqual("0.000", ExportRelativeTimeFormatter.FormatSeconds(baseTime.AddMilliseconds(-10), baseTime), "早于基准的异常时间应钳制为 0 秒");

var experimentPlan = GestureExperimentPlan.Create(new Random(20260814));
AssertEqual(180, experimentPlan.Count, "手势实验计划必须包含 180 个试次");
for (var gesture = 0; gesture < GestureExperimentPlan.GestureCount; gesture++)
{
    AssertEqual(30, experimentPlan.Count(item => item.Gesture == gesture), $"手势 {gesture} 必须恰好出现 30 次");
}
for (var index = 2; index < experimentPlan.Count; index++)
{
    var repeatedThreeTimes = experimentPlan[index - 2].Gesture == experimentPlan[index - 1].Gesture &&
                             experimentPlan[index - 1].Gesture == experimentPlan[index].Gesture;
    AssertEqual(false, repeatedThreeTimes, "同一种手势不能连续出现超过 2 次");
}

var experimentTags = Enumerable.Range(1, 5)
    .Select(index => new ExperimentTagDefinition($"F{index}", $"E2000000000000000000000{index}"))
    .ToArray();
var experiment = new GestureExperimentSession("S01", "01", experimentTags, experimentPlan);
var experimentStart = new DateTime(2026, 8, 14, 15, 0, 0, DateTimeKind.Local);
experiment.Begin(experimentStart);
AssertEqual(GestureExperimentPhase.Countdown, experiment.Phase, "实验应先进入倒计时阶段");
experiment.Advance(experimentStart.AddSeconds(3));
AssertEqual(GestureExperimentPhase.Recording, experiment.Phase, "倒计时后应进入采集阶段");
experiment.CaptureRawRead(experimentStart.AddSeconds(3.5), experimentTags[0].Epc, -52, 1);
experiment.CaptureRawRead(experimentStart.AddSeconds(4.2), experimentTags[1].Epc, -48, 1);
experiment.CaptureRawRead(experimentStart.AddSeconds(8.1), experimentTags[2].Epc, -61, 1);
var rawReads = experiment.GetRawReadSnapshot();
AssertEqual(2, rawReads.Count, "5 秒窗口外的读取不应写入当前试次");
AssertEqual(false, rawReads[0].IsValidWindow, "0～1 秒稳定阶段不属于有效分析区间");
AssertEqual(true, rawReads[1].IsValidWindow, "1～4 秒属于有效分析区间");
AssertEqual("F2", rawReads[1].Channel, "原始记录必须保留标签通道映射");

var epcSelectorField = typeof(GestureExperimentForm).GetField("_epcSelectors", BindingFlags.Instance | BindingFlags.NonPublic)
    ?? throw new InvalidOperationException("手势实验窗体缺少已读 EPC 绑定选择器。");
AssertEqual(typeof(ComboBox[]), epcSelectorField.FieldType, "EPC 必须通过只读下拉列表绑定，而不是手动文本输入");

Console.WriteLine("全部测试通过。");

void AssertEqual<T>(T expected, T actual, string message)
{
    if (!Equals(expected, actual))
    {
        throw new InvalidOperationException($"{message}：期望 {expected}，实际 {actual}。");
    }
}
