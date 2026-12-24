using Takupoke.Core;
using Xunit;

namespace Takupoke.Core.Tests;

public sealed class MappingRulesTests
{
    [Fact]
    public void PreparedLookupsChooseTheSameRulesAsReadingTheWholeList()
    {
        // The selection rules written out over the whole list, as they were before the lookups were prepared.
        static MappingRule[] Candidates(IReadOnlyList<MappingRule> rules, string source, string cls)
        {
            var text = MappingRules.Comparable(source); if (text.Length == 0) return [];
            bool Direct(MappingRule rule) => MappingRules.Comparable(rule.Alias) == text || MappingRules.Comparable(rule.FullName) == text;
            var found = rules.Where(rule => (rule.Classes is null || rule.Classes.Contains(cls)) && (Direct(rule) || rule.InternationalStudent == true
                && MappingRules.Comparable(rule.Alias).StartsWith("留 ", StringComparison.Ordinal) && MappingRules.Comparable(rule.Alias)[2..] == text)).ToArray();
            var specific = found.Where(rule => rule.Classes is not null).ToArray(); var scoped = specific.Length == 0 ? found : specific;
            var exact = scoped.Where(rule => rule.Alias == source || rule.FullName == source).ToArray(); if (exact.Length > 0) return exact;
            var normalized = scoped.Where(Direct).ToArray(); return normalized.Length == 0 ? scoped : normalized;
        }
        static string? Unique(IEnumerable<string> names) => names.Distinct().ToArray() is [var only] ? only : null;
        string[] names = ["架空A", "架空Ａ", " 架空A", "留 架空A", "留　架空Ａ", "架空B", "架空Ｂ", "留 架空B", "架空正式A", "架空正式Ａ", "架空正式B"]; string[] classes = ["2_IT", "3_IT", "2_CN"];
        var random = new Random(20320405); var matched = 0;
        for (var round = 0; round < 400; round++)
        {
            var list = Enumerable.Range(0, random.Next(1, 9)).Select(_ => new MappingRule(names[random.Next(names.Length)], names[random.Next(names.Length)],
                random.Next(2) == 0 ? null : classes.Where(_ => random.Next(2) == 0).ToArray(), random.Next(3) switch { 0 => true, 1 => false, _ => null })).ToArray();
            var rules = new MappingRules(list, list, []);
            foreach (var source in names.Append("").Append("架空なし"))
            {
                foreach (var cls in classes)
                {
                    var expected = Candidates(list, source, cls); matched += expected.Length;
                    Assert.Equal(Unique(expected.Select(rule => MappingRules.Comparable(rule.FullName))), rules.CanonicalSubject(source, cls));
                    Assert.Equal(expected.Length > 0 && expected.All(rule => rule.InternationalStudent == true), rules.IsInternational(source, cls));
                    var aliases = source.Length == 0 ? [] : list.Where(rule => (rule.Classes is null || rule.Classes.Contains(cls)) && MappingRules.Comparable(rule.Alias) == MappingRules.Comparable(source)).ToArray();
                    if (aliases.Any(rule => rule.Classes is not null)) aliases = aliases.Where(rule => rule.Classes is not null).ToArray();
                    if (aliases.Any(rule => rule.Alias == source)) aliases = aliases.Where(rule => rule.Alias == source).ToArray();
                    Assert.Equal(Unique(aliases.Select(rule => rule.FullName)), rules.Apply(new(source), cls).SubjectFullName);
                }
            }
        }
        Assert.True(matched > 1000);
    }
    [Fact]
    public void ManyRulesDoNotSlowDownEveryName()
    {
        var subjects = Enumerable.Range(0, 5000).Select(i => new MappingRule("架空科目" + i, "架空正式科目" + i)).ToArray();
        var rules = new MappingRules(subjects, [], []); var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 5000; i++) Assert.Equal("架空正式科目" + i, rules.CanonicalSubject("架空科目" + i, "3_IT"));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
    }
    [Fact]
    public void ExactSubjectSpellingTakesPriorityWithinThePreferredClass()
    {
        var rules = new MappingRules([
            new("架空科目A", "架空正式科目A", ["3_IT"]), new("架空科目Ａ", "架空別科目A", ["3_IT"]),
            new("架空科目A", "架空共通科目A")], [], [], [new("架空姓", "架空正式教員A", "架空正式科目A", "3_IT", 2032)]);
        Assert.Equal("架空正式科目A", rules.CanonicalSubject("架空科目A", "3_IT"));
        Assert.Equal("架空別科目A", rules.CanonicalSubject("架空科目Ａ", "3_IT"));
        Assert.Null(rules.CanonicalSubject("架空科目𝔸", "3_IT"));
        Assert.Equal("架空共通科目A", rules.CanonicalSubject("架空科目A", "2_IT"));
        Assert.Equal("架空姓", rules.SeparateChangeField("架空科目A（架空姓）", "3_IT", 2032).Teacher);
        Assert.Equal("", rules.SeparateChangeField("架空科目A（架空姓）", "3_IT", 2033).Teacher);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnExplicitOrdinarySubjectIsNotHiddenByOmittedInternationalPrefix(bool specific)
    {
        var rules = new MappingRules([new("架空科目A", "架空一般科目A", specific ? ["2_IT"] : null),
            new("留 架空科目A", "架空留学生科目A", ["2_IT"], true)], [], []);
        Assert.Equal(!specific, rules.IsInternational("架空科目A", "2_IT"));
        Assert.True(rules.IsInternational("留 架空科目A", "2_IT"));
        Assert.False(rules.IsInternational("架空科目A", "3_IT"));
    }
    [Fact]
    public void ConditionalTeacherUsesExactThenUniqueWidthMatchInItsOwnContext()
    {
        var subject = new MappingRule("留 架空正式科目A", "架空正式科目A", ["2_IT"], true);
        var context = new TeacherContextRule("架空姓Ａ", "架空正式教員A", "架空正式科目A", "2_IT", 2032);
        var rules = new MappingRules([subject], [], [], [context]);
        Assert.Equal("架空姓A", rules.SeparateChangeField("架空正式科目A(架空姓A)", "2_IT", 2032).Teacher);
        Assert.True(rules.IsInternationalChangeField("架空正式科目A(架空姓A)", "2_IT", 2032));
        Assert.False(rules.IsInternationalChangeField("架空正式科目A(架空姓A)", "2_IT", 2033));
        var ambiguous = new MappingRules([subject], [], [], [context, context with { Alias = "架空姓A", FullName = "架空別教員B" }]);
        var change = new ScheduleChange("2032-04-05", "2_IT", "1", "", "架空正式科目A(架空姓A)", "", "", "", "架空原文", "架空正規化");
        Assert.Equal("架空別教員B", ambiguous.Present(change).After.DetailTeacher);
        Assert.Equal("", ambiguous.SeparateChangeField("架空正式科目A(架空姓𝔸)", "2_IT", 2032).Teacher);
    }
    [Fact]
    public void OmittedInternationalShortSubjectStillResolvesItsConditionalTeacher()
    {
        var rules = new MappingRules([new("留 架空略科A", "架空正式科目A", ["2_IT"], true)], [], [],
            [new("架空姓", "架空正式教員A", "架空正式科目A", "2_IT", 2032)]);
        Assert.Equal("架空正式科目A", rules.CanonicalSubject("架空略科A", "2_IT"));
        Assert.Equal("架空姓", rules.SeparateChangeField("架空略科A（架空姓）", "2_IT", 2032).Teacher);
        Assert.True(rules.IsInternationalChangeField("架空略科A（架空姓）", "2_IT", 2032));
        Assert.False(rules.IsInternationalChangeField("架空略科A（架空姓）", "3_IT", 2032));
    }

    private static MappingRules Rules => new(
        [new("科A", "架空正式科目A"), new("科A", "架空専門科目A", ["2_CN"]), new("留 科B", "架空正式科目B", null, true)],
        [new("教A", "架空教員A"), new("教B", "架空教員B")], [new("室A", "架空教室A")],
        [new("教C", "架空教員C", "架空正式科目A", "1_CN", 2032)]);
    [Fact]
    public void ClassSpecificRulesTakePriorityAndMetadataKeepsSeparators()
    {
        var result = Rules.Apply(new("科A", "教A、 教B", "室A"), "2_CN");
        Assert.Equal("架空専門科目A", result.SubjectFullName);
        Assert.Equal("架空教員A、 架空教員B", result.TeacherFullName);
        Assert.Equal("架空教室A", result.RoomFullName);
    }
    [Fact]
    public void ContextualTeacherRequiresMatchingYearClassAndCanonicalSubject()
    {
        Assert.Equal("教C", Rules.SeparateChangeField("科A（教C）", "1_CN", 2032).Teacher);
        Assert.Equal("科A（教C）", Rules.SeparateChangeField("科A（教C）", "1_CN", 2033).Subject);
        Assert.Equal("科A（教C）", Rules.SeparateChangeField("科A（教C）", "2_CN", 2032).Subject);
    }
    [Theory]
    [InlineData("科A（教A）（室A）", "科A", "教A", "室A")]
    [InlineData("科A（未確認）", "科A（未確認）", "", "")]
    public void SeparatesOnlyConfirmedMetadata(string source, string subject, string teacher, string room)
    {
        Assert.Equal(new LessonNames(subject, teacher, room), Rules.SeparateChangeField(source));
    }
    [Fact]
    public void ConflictingExplicitMetadataPreservesOriginalSubject()
    {
        var change = new ScheduleChange("2032-04-05", "1_CN", "1", "科A", "科A（教A）", "教B", "", "", "fake", "fake");
        Assert.Equal("科A（教A）", Rules.Present(change).After.Subject);
        Assert.Equal("架空教員B", Rules.Present(change).After.TeacherFullName);
    }
    [Fact]
    public void AmbiguousNormalizedAliasesAreNotGuessed()
    {
        var rules = new MappingRules([new("Ａ", "架空科目A"), new("A", "架空科目B")], [], []);
        Assert.Equal("架空科目B", rules.CanonicalSubject("A", "1_CN"));
        Assert.Equal("架空科目A", rules.CanonicalSubject("Ａ", "1_CN"));
        Assert.Null(rules.CanonicalSubject("𝔸", "1_CN"));
        Assert.Equal("架空科目B", rules.Apply(new("A"), "1_CN").SubjectFullName);
    }

    [Fact]
    public void ScopedInternationalRuleWinsOverGenericAliasRegardlessOfOrder()
    {
        MappingRule generic = new("架空科目A", "架空正式科目A");
        MappingRule scoped = new("留 架空科目A", "架空正式科目A", ["1_CN"], true);
        foreach (var rules in new[] { new MappingRules([generic, scoped], [], []), new MappingRules([scoped, generic], [], []) })
        {
            Assert.True(rules.IsInternational("架空科目A", "1_CN"));
            Assert.False(rules.IsInternational("架空科目A", "2_CN"));
            Assert.Equal("架空正式科目A", rules.Apply(new("架空科目A"), "1_CN").SubjectFullName);
        }
    }
    [Theory]
    [InlineData("科A（教C）（室A）")]
    [InlineData("科A（室A）（教C）")]
    [InlineData("科A(室A)(教C)")]
    public void ContextualTeacherAndConfirmedRoomSeparateInEitherOrder(string source)
    {
        Assert.Equal(new LessonNames("科A", "教C", "室A"), Rules.SeparateChangeField(source, "1_CN", 2032));
        Assert.Contains("教C", Rules.SeparateChangeField(source, "1_CN", 2033).Subject);
        Assert.Contains("教C", Rules.SeparateChangeField(source, "2_CN", 2032).Subject);
        Assert.Contains("未確認", Rules.SeparateChangeField("科A（未確認）（教C）", "1_CN", 2032).Subject);
    }

}
