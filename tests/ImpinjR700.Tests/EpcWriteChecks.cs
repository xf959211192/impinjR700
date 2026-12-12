using System;
using System.Linq;
using Impinj.OctaneSdk;
using ImpinjR700;

internal static class EpcWriteChecks
{
    public static void Run()
    {
        const string oldEpc = "E200448C5534420A64206F2C";
        const string newEpc = "E200448C5534420A66206F2C";
        const string tid = "E28011912000123456789ABC";
        var target = new EpcWriteTarget(oldEpc, 0x3400, tid);
        var parsed = EpcWriter.ParseRequest(target, "e200 448c 5534 420a 6620 6f2c", " abcd 1234 ");
        Check(parsed.Epc == newEpc && parsed.Password == "ABCD1234", "应规范化十六进制 EPC 和访问密码");
        Reject<ArgumentException>(() => EpcWriter.ParseRequest(target, "6620", ""), "拒绝不同长度的 EPC");
        Reject<ArgumentException>(() => EpcWriter.ParseRequest(target, oldEpc, ""), "拒绝相同的 EPC");
        Reject<ArgumentException>(() => EpcWriter.ParseRequest(target, newEpc[..23] + "Z", ""), "拒绝非十六进制 EPC");
        Reject<ArgumentException>(() => EpcWriter.ParseRequest(target, newEpc, "ABCDEF"), "拒绝不完整的访问密码");
        Reject<InvalidOperationException>(() => EpcWriter.GetSingleTag(Array.Empty<EpcWriteTarget>()), "拒绝没有标签的扫描");
        Reject<InvalidOperationException>(() => EpcWriter.GetSingleTag(new[] { target, target with { Tid = tid[..23] + "D" } }),
            "相同 EPC 的不同 TID 仍应被视为多个目标");
        Reject<InvalidOperationException>(() => EpcWriter.GetSingleTag(new[] { target with { Pc = 0x2800 } }), "拒绝 PC 与报告长度不一致的标签");
        Check(EpcWriter.GetSingleTag(new[] { target, target }) == target, "同一标签的重复读数应去重");

        Check(EpcWriter.GetSerializedTid(tid + "0000") == tid &&
            EpcWriter.GetSerializedTid(tid[..20]) == null &&
            EpcWriter.GetSerializedTid(tid[..8] + "0000" + tid[12..]) == null, "仅以完整序列化 TID 定位");
        var sequence = EpcWriter.CreateWriteSequence(3, target, parsed);
        Check(sequence.AntennaId == 3 && sequence.ExecutionCount == 1 &&
            sequence.SequenceStopTrigger == SequenceTriggerType.ExecutionCount, "写入应限制在指定天线且只执行一次");
        Check(sequence.TargetTag.MemoryBank == MemoryBank.Tid && sequence.TargetTag.BitPointer == 0 &&
            sequence.TargetTag.Data == tid, "有序列化 TID 时应按 TID 定位");
        Check(sequence.Ops.Single() is TagWriteOp operation && operation.MemoryBank == MemoryBank.Epc &&
            operation.WordPointer == 2 && operation.Data.ToHexString() == newEpc &&
            operation.AccessPassword.ToHexString() == "ABCD1234", "等长度写入只改 EPC 数据字");

        var noTid = EpcWriter.CreateWriteSequence(1, target with { Tid = null }, parsed with { Password = null });
        Check(noTid.TargetTag.MemoryBank == MemoryBank.Epc && noTid.TargetTag.BitPointer == 16 &&
            noTid.TargetTag.Data == "3400" + oldEpc, "没有 TID 时应匹配 PC 和完整原 EPC");

        var settings = new Settings
        {
            Antennas = new AntennaConfigGroup(),
            AutoStart = new AutoStartConfig(),
            AutoStop = new AutoStopConfig(),
            Filters = new FilterSettings(),
            Report = new ReportConfig()
        };
        settings.Antennas.Add(new AntennaConfig { PortNumber = 1, IsEnabled = true });
        settings.Antennas.Add(new AntennaConfig { PortNumber = 2, IsEnabled = false });
        settings.Filters.Mode = TagFilterMode.OnlyFilter1;
        var temporary = EpcWriter.CreateTemporarySettings(settings, 2, TimeSpan.FromSeconds(3));
        Check(settings.Antennas.GetAntenna(1).IsEnabled && !settings.Antennas.GetAntenna(2).IsEnabled &&
            settings.Filters.Mode == TagFilterMode.OnlyFilter1, "临时配置应保留原设置快照");
        Check(!temporary.Antennas.GetAntenna(1).IsEnabled && temporary.Antennas.GetAntenna(2).IsEnabled &&
            temporary.Filters.Mode == TagFilterMode.None && temporary.Report.IncludePcBits &&
            temporary.Report.IncludeFastId && temporary.AutoStop.DurationInMs == 3500,
            "扫描应使用单天线、短时自动停止，并报告 PC 与 FastID");
    }

    private static void Reject<T>(Action action, string message) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new InvalidOperationException(message);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
