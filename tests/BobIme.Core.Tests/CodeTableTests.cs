using System.Text;

namespace BobIme.Core.Tests;

public class CodeTableTests
{
    private static readonly CodeTable Table = TestDict.Synthetic;

    [Fact]
    public void Query_PutsShortCodeHitsFirst() =>
        Assert.Equal(["a", "a", "aa"], Table.Query("a").Select(c => c.Code));

    [Fact]
    public void Query_DedupesSameTextAcrossCodeLengths() =>
        Assert.Equal(["工", "戈", "式"], Table.Query("a").Select(c => c.Text));

    [Fact]
    public void Query_MatchesLongerCodesAsPrefix() =>
        Assert.Equal(["阵", "除", "队"], Table.Query("bl").Select(c => c.Text));

    [Fact]
    public void Query_PutsSingleCharsAheadOfPhrasesOfTheSameCode()
    {
        // 极点原表 qqqq 把「狗狗」写在「金」前面，同码那一趟要反过来。
        var table = WubiTable([new("狗狗", "qqqq", 1), new("金", "qqqq", 2)]);

        Assert.Equal(["金", "狗狗"], table.Query("qqqq").Select(c => c.Text));
    }

    [Fact]
    public void Query_KeepsShortCodeFirstWithinTheSingleCharPass()
    {
        // 单字这一遍仍旧按码长由短到长，简码先出没有被词组挤掉。
        var table = WubiTable([new("语", "yyyy", 1), new("言", "y", 2), new("语言", "yy", 3)]);

        Assert.Equal(["言", "语", "语言"], table.Query("y").Select(c => c.Text));
    }

    [Fact]
    public void Query_TreatsAnAstralCharAsASingleCharButRare()
    {
        // 增补平面的字一个写成一对代理，长度是 2 却仍是单字；GB2312 之外的它归生僻段，排在词组后面。
        var astral = char.ConvertFromUtf32(0x20000);
        var table = WubiTable([new("中国", "aaaa", 1), new(astral, "aaab", 2)]);

        Assert.Equal(["中国", astral], table.Query("a").Select(c => c.Text));
    }

    [Fact]
    public void Query_PutsRareSingleCharsAfterPhrases()
    {
        // pwym 上「空调」是词组、「寯」是 GB2312 之外的生僻字：词组先出，用户真实反馈的那一例。
        var table = WubiTable([new("空调", "pwym", 1), new("寯", "pwym", 2)]);

        Assert.Equal(["空调", "寯"], table.Query("pwym").Select(c => c.Text));
    }

    [Fact]
    public void Query_PutsIconsEvenAfterRareSingleChars()
    {
        // 词库表尾挂着 emoji：同码时常用单字、词组、生僻字全走完，才轮到它。
        var table = WubiTable([new("考虑", "ftha", 1), new("老虎", "ftha", 2), new("寯", "ftha", 3), new("🐯", "ftha", 4)]);

        Assert.Equal(["考虑", "老虎", "寯", "🐯"], table.Query("ftha").Select(c => c.Text));
    }

    [Fact]
    public void Query_TreatsACharacterOutsideHanBlocksAsAnIcon()
    {
        // 西里尔字母、÷ 这类也在词库表尾，和 emoji 一样算图标垫底，不占生僻字的席位。
        var table = WubiTable([new("Д", "aaaa", 1), new("÷", "aaaa", 2), new("工", "aaaa", 3)]);

        Assert.Equal(["工", "Д", "÷"], table.Query("aaaa").Select(c => c.Text));
    }

    [Fact]
    public void Query_LimitCutsInsideTheSingleCharPass()
    {
        // 取一页就只从常用单字里取，词组不会因为原本排在前面而占掉席位。
        var table = WubiTable([new("狗狗", "qqqq", 1), new("金", "qqqq", 2), new("鑫", "qqqq", 3)]);

        Assert.Equal(["金", "鑫"], table.Query("qqqq", 2).Select(c => c.Text));
    }

    [Fact]
    public void Query_PreservesTheOrderInsideEachPass() =>
        // 两遍各自维持原本那一套次序：单字仍按码长再按编码，词组接在后面照同样的次序。
        Assert.Equal(["全", "金", "狗狗", "珠联璧合"], WubiTable([
            new("狗狗", "qqqq", 1), new("金", "qqqq", 2), new("全", "qqqk", 3), new("珠联璧合", "qqqq", 4),
        ]).Query("qqq").Select(c => c.Text));

    private static CodeTable WubiTable(params Candidate[] entries) => new(entries);

    private static CodeTable PinyinTable(params Candidate[] entries) => new(entries, CodeTableFormat.Pinyin);

    [Fact]
    public void Query_RespectsLimit() => Assert.Equal(2, Table.Query("a", 2).Count);

    [Theory]
    [InlineData("zz")]
    [InlineData("blgf")]
    public void Query_ReturnsEmptyForUnknownPrefix(string prefix) => Assert.Empty(Table.Query(prefix));

    [Theory]
    [InlineData("")]
    [InlineData("blggh")]
    public void Query_RejectsPrefixOutsideCodeLengthRange(string prefix) => Assert.Empty(Table.Query(prefix));

    [Fact]
    public void Query_LimitNonPositiveReturnsEmpty() => Assert.Empty(Table.Query("a", 0));

    [Fact]
    public void PinyinQuery_OrdersAcrossCodeLengthsByWeight() =>
        Assert.Equal(["是", "说", "时", "上", "少", "手机"], TestDict.SyntheticPinyin.Query("sh").Select(c => c.Text));

    [Fact]
    public void PinyinQuery_PutsSingleCharsAheadOfHigherWeightPhrases()
    {
        // 规范 词频最高，可它是词组：单字那一遍走完才轮到它。
        var table = PinyinTable(
            new("规范", "guifan", 1, 500),
            new("鬼", "gui", 2, 300),
            new("贵", "gui", 3, 100));

        Assert.Equal(["鬼", "贵", "规范"], table.Query("gui").Select(c => c.Text));
    }

    [Fact]
    public void PinyinQuery_PutsTheExactCodeAheadOfLongerCodes()
    {
        // 用户反馈：打 pi 时排前面的是 平（ping）、片（pian），而 pi 码最高频的 皮 被压到后面。
        var table = PinyinTable(
            new("平", "ping", 1, 1_400_000),
            new("片", "pian", 2, 860_000),
            new("皮", "pi", 3, 488_000));

        Assert.Equal(["皮", "平", "片"], table.Query("pi").Select(c => c.Text));
    }

    [Fact]
    public void PinyinQuery_LongerCodesStillFollowWeightOrderAfterTheExactCode()
    {
        // 敲满的那一码走完，更长的码仍按词频：ping 码的字在 pian 前面，因为 平 比 片 高频。
        var table = PinyinTable(
            new("片", "pian", 1, 860_000),
            new("平", "ping", 2, 1_400_000));

        Assert.Equal(["平", "片"], table.Query("pi").Select(c => c.Text));
    }

    [Fact]
    public void PinyinQuery_KeepsWeightOrderWithinThePhrasePass() =>
        Assert.Equal(["鬼", "规范", "规定"], PinyinTable([
            new("规定", "guiding", 1, 200), new("规范", "guifan", 2, 500), new("鬼", "gui", 3, 300),
        ]).Query("gui").Select(c => c.Text));

    [Fact]
    public void PinyinQuery_LimitCutsInsideTheSingleCharPass()
    {
        var table = PinyinTable(
            new("规范", "guifan", 1, 500),
            new("鬼", "gui", 2, 300),
            new("贵", "gui", 3, 100));

        Assert.Equal(["鬼"], table.Query("gui", 1).Select(c => c.Text));
    }

    [Fact]
    public void PinyinQuery_ReadsOnlyThePrefixBucket() =>
        Assert.DoesNotContain("咱", TestDict.SyntheticPinyin.Query("s").Select(c => c.Text));

    [Fact]
    public void PinyinQuery_FindsLowWeightEntryDeepInABigBucket()
    {
        // 六万条以上噪声压在前头，曾经扫到封顶就停的写法就会把末尾那条丢掉。
        var noisy = Enumerable.Range(0, 60_001).Select(i => new Candidate($"词{i}", "shi", i, 1_000_000)).ToList();
        noisy.Add(new("手机", "shouji", 60_002, 1));
        var table = new CodeTable(noisy, CodeTableFormat.Pinyin);

        Assert.Equal("手机", table.Query("shou").Select(c => c.Text).SingleOrDefault());
    }

    [Fact]
    public void PinyinQuery_PutsRareSingleCharsAfterPhrases()
    {
        // 玥 不在 GB2312：哪怕词频 900 压过词组，也排在词组后面。
        var table = PinyinTable(
            new("约会", "yuehui", 1, 50),
            new("玥", "yue", 2, 900));

        Assert.Equal(["约会", "玥"], table.Query("yue").Select(c => c.Text));
    }

    [Fact]
    public void PinyinQuery_PutsIconsEvenAfterRareSingleChars()
    {
        // 桶内预排也是四段：词频再高的 emoji 也排在生僻字后面。
        var table = PinyinTable(
            new("约会", "yuehui", 1, 50),
            new("玥", "yue", 2, 900),
            new("🐯", "yue", 3, 999));

        Assert.Equal(["约会", "玥", "🐯"], table.Query("yue").Select(c => c.Text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    public void PinyinQuery_RejectsPrefixThatCannotStartACode(string prefix) =>
        Assert.Empty(TestDict.SyntheticPinyin.Query(prefix));

    [Theory]
    [InlineData("pofang", "破防")]
    [InlineData("neijuan", "内卷")]
    [InlineData("tangping", "躺平")]
    [InlineData("dazi", "搭子")]
    public void RealPinyin_HoldsWordsRankedBelowTheOldScanCap(string code, string expected) =>
        // 这几个词一直在表里，但全局词频排在八万到二十万位，扫到六万条封顶的旧写法永远查不到。
        Assert.Contains(expected, TestDict.Pinyin.Query(code).Select(c => c.Text));

    [Fact]
    public void RealPinyin_HighestWeightComesFirst() => Assert.Equal("的", TestDict.Pinyin.Query("de")[0].Text);

    [Fact]
    public void RealPinyin_PutsTheExactCodeAheadOfLongerCodes()
    {
        // 用户反馈的那一码：pi 码最高频的 皮 被 平（ping）、片（pian）挤到第四，
        // 现在先出 pi 码整组，平、片要打全 ping、pian 才靠前。
        var hits = TestDict.Pinyin.Query("pi");

        Assert.Equal("皮", hits[0].Text);
        Assert.All(hits.Take(5), c => Assert.Equal("pi", c.Code));
        var texts = hits.Select(c => c.Text).ToList();
        Assert.True(texts.IndexOf("皮") < texts.IndexOf("平"));
    }

    [Fact]
    public void RealPinyin_OrderGoesCommonSinglesThenPhrasesThenRareSingles()
    {
        // 真表 gui：常用单字在前（头席是词频最高的 鬼），788 个词组居中，188 个 GB2312 外的生僻字垫底。
        var hits = TestDict.Pinyin.Query("gui");

        Assert.NotEmpty(hits);
        Assert.Equal("鬼", hits[0].Text);
        AssertKindsAscending(hits);
    }

    [Fact]
    public void RealDict_OrderGoesCommonSinglesThenPhrasesThenRareSingles()
    {
        // 真表 qqq：常用单字在前，词组居中，夠、鉹 这两个生僻字垫底。
        var hits = TestDict.Table.Query("qqq");

        Assert.NotEmpty(hits);
        Assert.False(IsPhrase(hits[0]));
        AssertKindsAscending(hits);
    }

    [Fact]
    public void RealDict_PutsThePhraseAheadOfTheRareChar() =>
        // 用户反馈的那一码：极点原表里 空调 在 寯 前面，1.1.10 的单字先出颠倒过，现在排回来。
        Assert.Equal(["空调", "寯"], TestDict.Table.Query("pwym").Select(c => c.Text).Take(2));

    [Fact]
    public void RealDict_PutsTheIconAfterPhrasesAndRareChars()
    {
        // 用户反馈的那一码：ftha 在表尾 emoji 区还挂着一只 🐯，它得排在最后。
        var hits = TestDict.Table.Query("ftha");

        Assert.Equal(["考虑", "老虎", "🐯"], hits.Select(c => c.Text).Take(3));
        AssertKindsAscending(hits);
    }

    /// <summary>四段序：常用单字（0）→ 词组（1）→ 生僻单字（2）→ 图标（3），只许单调不减。</summary>
    private static void AssertKindsAscending(IReadOnlyList<Candidate> hits)
    {
        var last = 0;
        foreach (var candidate in hits)
        {
            var kind = Kind(candidate);
            if (kind < last)
            {
                Assert.Fail($"「{candidate.Text}」({candidate.Code}) 落在第 {kind} 段，排在了第 {last} 段后面");
            }

            last = kind;
        }
    }

    private static int Kind(Candidate candidate) =>
        IsPhrase(candidate) ? 1 : !IsHan(candidate) ? 3 : IsCommonSingle(candidate) ? 0 : 2;

    private static bool IsHan(Candidate candidate) => Rune.GetRuneAt(candidate.Text, 0).Value is
        (>= 0x4E00 and <= 0x9FFF) or (>= 0x3400 and <= 0x4DBF) or (>= 0xF900 and <= 0xFAFF)
        or (>= 0x20000 and <= 0x2FA1F) or (>= 0x30000 and <= 0x323AF);

    private static bool IsCommonSingle(Candidate candidate) =>
        candidate.Text.Length == 1 && CommonChars.Contains(candidate.Text[0]);

    /// <summary>码表意义上的词组：不止一个字符。增补平面的字写成一代理对，这里算一个字符。</summary>
    private static bool IsPhrase(Candidate candidate) => candidate.Text.EnumerateRunes().Count() > 1;

    [Theory]
    [InlineData("k", "中")]
    [InlineData("r", "的")]
    [InlineData("w", "人")]
    [InlineData("khlg", "中国")]
    [InlineData("ggtt", "五笔")]
    [InlineData("ltif", "输入法")]
    public void RealDict_FirstCandidateMatchesKnownCode(string code, string expected) =>
        Assert.Equal(expected, TestDict.Table.Query(code)[0].Text);

    [Theory]
    [InlineData("ruuj", "抖音")]
    [InlineData("hktf", "点赞")]
    [InlineData("kfsg", "吐槽")]
    [InlineData("tmwy", "微信")]
    public void RealDict_HoldsTheRecentWords(string code, string expected) =>
        // 换极点 86 就是为了这批新词，老词库这些码位里根本没有这些字面。
        Assert.Contains(expected, TestDict.Table.Query(code).Select(c => c.Text));

    [Fact]
    public void RealDict_ExcludesCodeTablePunctuationEntries()
    {
        Assert.Empty(TestDict.Table.Query("cobd"));
        Assert.Empty(TestDict.Table.Query("cohb"));

        var llll = TestDict.Table.Query("llll").Select(c => c.Text);
        Assert.DoesNotContain("〇", llll);
        Assert.Contains("田", llll);

        // 这些编码原本被私用区的空白词条占着，过滤后必须还原成正常词。
        Assert.All(TestDict.Table.Query("nhty"), c => Assert.Equal('收', c.Text[0]));

        // 声调字母块清空，但 cosx 上的 π 不属于这一类，要留着。
        Assert.Empty(TestDict.Table.Query("copa"));
        Assert.Empty(TestDict.Table.Query("copv"));
        Assert.Equal(["π"], TestDict.Table.Query("cosx").Select(c => c.Text));

        // 日语假名两块同样清空。
        Assert.Empty(TestDict.Table.Query("cojp"));
        Assert.Empty(TestDict.Table.Query("copj"));
    }

    [Fact]
    public void RealDict_ThreeLetterPrefixOnlyYieldsLongerCodes()
    {
        var candidates = TestDict.Table.Query("ltl");

        Assert.NotEmpty(candidates);
        Assert.All(candidates, c => Assert.Equal(4, c.Code.Length));
    }
}
