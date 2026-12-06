using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

namespace FuckThisJIT.Tests;

[TestFixture]
public sealed class RaidReportTests
{
    private static JitCompile Compile(int stage, bool main, long exclusiveUs, string category = JitCategory.Method,
        string cache = JitCompile.New, string name = "A:B ()", double startMs = 0)
    {
        return new JitCompile
        {
            StartMs = startMs,
            Stage = stage,
            MainThread = main,
            ThreadId = main ? 1u : 7u,
            InclusiveUs = exclusiveUs,
            ExclusiveUs = exclusiveUs,
            Category = category,
            CacheStatus = cache,
            Token = category == JitCategory.Method ? 0x06000001u : 0u,
            Name = name,
            Key = string.Empty,
        };
    }

    [TestCase("(wrapper runtime-invoke) <Module>:runtime_invoke_void (object,intptr,intptr,intptr)", 0u, "wrapper runtime-invoke")]
    [TestCase("(wrapper dynamic-method) DMD<Foo>:Bar ()", 0u, "wrapper dynamic-method")]
    [TestCase("(wrapper managed-to-native) System.Object:__icall_wrapper (intptr)", 0u, "wrapper managed-to-native")]
    [TestCase("Foo.Bar:Baz (int)", 0u, "method")]
    [TestCase("(wrapper broken Foo:Bar", 0u, "method")]
    [TestCase("(wrapper ) Foo:Bar ()", 0u, "method")]
    [TestCase("", 0u, "unknown")]
    [TestCase(null, 0u, "unknown")]
    [TestCase("(wrapper runtime-invoke) Foo:Bar ()", 0x06000001u, "method")]
    public void Parse_ClassifiesFromTokenAndNamePrefix(string name, uint token, string expected)
    {
        Assert.That(JitCategory.Parse(name, token), Is.EqualTo(expected));
    }

    [Test]
    public void Totals_SplitMethodsByCacheStatusAndKeepStageAndThreadApart()
    {
        var compiles = new List<JitCompile>
        {
            Compile(1, true, 300, cache: JitCompile.New),
            Compile(1, true, 500, cache: JitCompile.New),
            Compile(1, true, 200, cache: JitCompile.Cached),
            Compile(1, true, 100, category: "wrapper runtime-invoke", cache: JitCompile.NotApplicable),
            Compile(1, false, 9000),
            Compile(0, true, 8000),
        };

        var totals = RaidSummary.Totals(compiles, 1, mainThread: true);

        Assert.That(totals, Has.Count.EqualTo(3));
        Assert.That(totals[0].Label, Is.EqualTo("method/new"));
        Assert.That(totals[0].Count, Is.EqualTo(2));
        Assert.That(totals[0].ExclusiveUs, Is.EqualTo(800));
        Assert.That(totals[1].Label, Is.EqualTo("method/cached"));
        Assert.That(totals[2].Label, Is.EqualTo("wrapper runtime-invoke"));
        Assert.That(RaidSummary.Totals(compiles, 1, mainThread: false), Has.Count.EqualTo(1));
        Assert.That(RaidSummary.Totals(compiles, 2, mainThread: true), Is.Empty);
    }

    [Test]
    public void TopMainThread_OrdersByExclusiveTimeThenStartAndHonoursTheLimit()
    {
        var compiles = new List<JitCompile>
        {
            Compile(1, true, 100, startMs: 3),
            Compile(1, true, 900, startMs: 2),
            Compile(1, true, 100, startMs: 1),
            Compile(1, false, 5000),
            Compile(0, true, 7000),
        };

        var top = RaidSummary.TopMainThread(compiles, 1, 2);

        Assert.That(top, Has.Count.EqualTo(2));
        Assert.That(top[0].ExclusiveUs, Is.EqualTo(900));
        Assert.That(top[1].StartMs, Is.EqualTo(1), "equal exclusive times keep the earlier compile first");
    }

    [Test]
    public void TopWrapperNames_GroupsByNameOnTheMainThreadAndSkipsMethods()
    {
        var compiles = new List<JitCompile>
        {
            Compile(1, true, 100, "wrapper dynamic-method", JitCompile.NotApplicable, "DMD:A ()"),
            Compile(0, true, 250, "wrapper dynamic-method", JitCompile.NotApplicable, "DMD:A ()"),
            Compile(1, true, 300, "wrapper runtime-invoke", JitCompile.NotApplicable, "RI:B ()"),
            Compile(1, false, 9000, "wrapper runtime-invoke", JitCompile.NotApplicable, "RI:C ()"),
            Compile(1, true, 9000),
        };

        var top = RaidSummary.TopWrapperNames(compiles, 10);

        Assert.That(top, Has.Count.EqualTo(2));
        Assert.That(top[0].Name, Is.EqualTo("DMD:A ()"));
        Assert.That(top[0].Count, Is.EqualTo(2));
        Assert.That(top[0].ExclusiveUs, Is.EqualTo(350));
        Assert.That(top[1].Name, Is.EqualTo("RI:B ()"));
    }

    [Test]
    public void WriteCompiles_WritesAHeaderAndOneFlattenedRowPerCompile()
    {
        var compiles = new List<JitCompile>
        {
            Compile(1, true, 1500, name: "A:B (\tint)\nx", startMs: 12.5),
            Compile(2, false, 20, "wrapper delegate-invoke", JitCompile.NotApplicable, "D:E ()"),
        };
        var writer = new StringWriter { NewLine = "\n" };

        RaidReportWriter.WriteCompiles(writer, compiles);

        var lines = writer.ToString().Split('\n');
        Assert.That(lines, Has.Length.EqualTo(4), "header, two rows and the trailing newline");
        Assert.That(lines[0], Is.EqualTo("start_ms\tstage\tthread\tinclusive_us\texclusive_us\tcategory\tcache\ttoken\tname\tkey"));
        Assert.That(lines[1], Is.EqualTo("12.500\tgameplay\tmain\t1500\t1500\tmethod\tnew\t0x06000001\tA:B ( int) x\t"));
        Assert.That(lines[2].Split('\t')[2], Is.EqualTo("7"));
        Assert.That(lines[2].Split('\t')[1], Is.EqualTo("ending"));
    }

    [Test]
    public void WriteSummary_ReportsTotalsAndTolleratesAnEmptyRaid()
    {
        var info = new RaidRunInfo { PluginVersion = "0.0.0", EndedBy = "main menu", DurationMs = 1000, GameplayStartMs = 400 };
        var writer = new StringWriter { NewLine = "\n" };

        RaidReportWriter.WriteSummary(writer, info, new List<JitCompile> { Compile(1, true, 2500, cache: JitCompile.Cached) });
        var text = writer.ToString();

        Assert.That(text, Does.Contain("Raid wall time: 1000.000 ms"));
        Assert.That(text, Does.Contain("Stage durations: loading 400.000 ms, gameplay 600.000 ms, ending 0.000 ms"));
        Assert.That(text, Does.Contain("method/cached"));
        Assert.That(text, Does.Contain("2.500 ms in gameplay"));

        var empty = new StringWriter { NewLine = "\n" };
        Assert.DoesNotThrow(() => RaidReportWriter.WriteSummary(empty, info, new List<JitCompile>()));
    }
}
