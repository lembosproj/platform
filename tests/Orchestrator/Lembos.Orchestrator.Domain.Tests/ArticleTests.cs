using Lembos.Core;
using Lembos.Core.Infrastructure;

namespace Lembos.Orchestrator.Domain.Tests;

[TestClass]
public class ArticleTests
{
    // Why: a message names its subject from a value, so the article cannot be chosen when it is written. A rule that
    // looked at letters alone would say "a hour" and "an user", and nothing fails to say so.
    [TestMethod]
    [DataRow("component", "a component")]
    [DataRow("environment", "an environment")]
    [DataRow("hour", "an hour")]
    [DataRow("user", "a user")]
    [DataRow("unknown", "an unknown")]
    [DataRow("union", "a union")]
    [DataRow("one", "a one")]
    [DataRow("8-hour", "an 8-hour")]
    [DataRow("11-minute", "an 11-minute")]
    [DataRow("10-minute", "a 10-minute")]
    [DataRow("1.5-day", "a 1.5-day")]
    [DataRow("SSH", "an SSH")]
    [DataRow("URL", "a URL")]
    [DataRow("UUID", "a UUID")]
    [DataRow("AWS", "an AWS")]
    public void Before_ChoosesBySound(string word, string expected) =>
        Assert.AreEqual(expected, Article.Before(word));

    [TestMethod]
    public void Before_ReadsAnEnumValueByItsName()
    {
        // Given / When / Then
        Assert.AreEqual("an AwsAccount", Article.Before(ExecutionTargetType.AwsAccount));
        Assert.AreEqual("a GcpProject", Article.Before(ExecutionTargetType.GcpProject));
        Assert.AreEqual("an Environment", Article.Before(BlueprintType.Environment));
    }

    [TestMethod]
    public void CapitalBefore_CapitalisesTheArticleOnly()
    {
        // Given / When / Then
        Assert.AreEqual("An environment", Article.CapitalBefore("environment"));
        Assert.AreEqual("A component", Article.CapitalBefore("component"));
    }
}
