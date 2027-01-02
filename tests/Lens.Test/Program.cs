using System.Xml.Linq;
using Lens.Test;

var suite = new Suite();
ComparisonTests.Register(suite);
ScheduleTests.Register(suite);
StoreTests.Register(suite);
MetricsTests.Register(suite);
FeedTests.Register(suite);
ContractTests.Register(suite);
JsonMatcherTests.Register(suite);
RssHubTests.Register(suite);
HealingTests.Register(suite);
MigrationTests.Register(suite);
AnomalyTests.Register(suite);
FormulaTests.Register(suite);
SemanticAlertTests.Register(suite);
McpProtocolTests.Register(suite);
NotificationTests.Register(suite);
PushSensorTests.Register(suite);
IciLauncherTests.Register(suite);
WebMcpPolicyTests.Register(suite);
AttentionRankTests.Register(suite);
RecipePackageTests.Register(suite);

suite.Cases.Add(new XAttribute("tests", suite.Cases.Elements().Count()), new XAttribute("failures", suite.Failures));
if (args.Length == 1)
{
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[0]))!);
    suite.Cases.Save(args[0]);
}
Console.WriteLine($"{suite.Cases.Elements().Count()} scenarios, {suite.Failures} failures");
return suite.Failures;
