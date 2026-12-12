using System;
using System.IO;
using System.Linq;
using ImpinjR700;

internal static class EpcMergeChecks
{
    public static void Run()
    {
        const string epcA = "E200 448C 5534 420A 6420 6F2C";
        const string epcB = "E200 448C 5534 420A 6620 6F2C";
        const string epcC = "1234 ABCD";
        const string epcD = "BEEF";

        var initial = EpcMergeMap.Empty;
        var first = initial.Merge(new[] { epcA, epcB, string.Empty }, epcB);
        Check(first.Resolve(epcA) == epcB && first.Resolve(epcB.ToLowerInvariant()) == epcB &&
            first.Resolve("   ") == epcB && first.Resolve(epcD) == epcD, "手动合并应覆盖所有选中成员并保留其他 EPC");
        Check(ReferenceEquals(first, first.Merge(new[] { epcA, epcB }, epcA)), "同组成员不能重复创建分组");

        var next = first.Merge(new[] { epcA, epcC }, epcC);
        Check(next.GetMembers(epcC).Count() == 4 && next.Resolve(epcB) == epcC &&
            first.Resolve(epcB) == epcB, "合并已有分组应保留全部成员与旧快照");

        var distinct = next.Merge(new[] { epcD, "ABCD" }, epcD);
        var restored = distinct.Unmerge(new[] { epcB });
        Check(restored.Resolve(epcA) == epcA && restored.Resolve(epcB) == epcB && restored.Resolve("") == "" &&
            restored.Resolve("ABCD") == epcD, "取消合并应恢复所有原码，独立分组仍生效");

        var directory = Path.Combine(Path.GetTempPath(), $"ImpinjR700-EpcMergeTest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "merges.json");
        try
        {
            Check(ReferenceEquals(EpcMergeMap.Load(path), initial), "首次启动应没有合并设置");
            first.Save(path);
            distinct.Save(path);
            var loaded = EpcMergeMap.Load(path);
            Check(loaded.Resolve(epcA) == epcC && loaded.Resolve("ABCD") == epcD &&
                loaded.Resolve(string.Empty) == epcC, "重启后应恢复代表 EPC、空白 EPC 与独立分组");
            Check(Directory.GetFiles(directory).Length == 1, "正常保存后应只保留配置文件");
            initial.Save(path);
            EpcMergeUiChecks.Run(path);
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(directory);
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success)
        {
            throw new InvalidOperationException(message);
        }
    }
}
