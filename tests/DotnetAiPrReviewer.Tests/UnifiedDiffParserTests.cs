using DotnetAiPrReviewer.Core.Diff;

namespace DotnetAiPrReviewer.Tests;

public sealed class UnifiedDiffParserTests
{
    [Fact]
    public void Parse_ExtractsExactAddedAndModifiedLineNumbersAcrossMultipleFilesAndHunks()
    {
        const string diff = """
            diff --git a/src/OrderService.cs b/src/OrderService.cs
            index 1111111..2222222 100644
            --- a/src/OrderService.cs
            +++ b/src/OrderService.cs
            @@ -10,3 +10,4 @@ public class OrderService
                 public void Keep() {}
            -    public Task Run() => Task.CompletedTask;
            +    public async void Run()
            +    {
            +        await Task.Delay(1);
                 }
            @@ -40,2 +41,2 @@ public class OrderService
                 var x = 1;
            -    var y = 2;
            +    var y = 3;
            diff --git a/src/Deleted.cs b/src/Deleted.cs
            deleted file mode 100644
            --- a/src/Deleted.cs
            +++ /dev/null
            @@ -1,2 +0,0 @@
            -class Deleted {}
            diff --git a/src/NewFile.cs b/src/NewFile.cs
            new file mode 100644
            --- /dev/null
            +++ b/src/NewFile.cs
            @@ -0,0 +1,3 @@
            +public class NewFile
            +{
            +}
            """;

        var parsed = UnifiedDiffParser.Parse(diff);

        Assert.True(parsed.ContainsKey("src/OrderService.cs"));
        Assert.Equal(new[] { 11, 12, 13, 42 }, parsed["src/OrderService.cs"].OrderBy(x => x).ToArray());

        Assert.False(parsed.ContainsKey("src/Deleted.cs"));

        Assert.True(parsed.ContainsKey("src/NewFile.cs"));
        Assert.Equal(new[] { 1, 2, 3 }, parsed["src/NewFile.cs"].OrderBy(x => x).ToArray());
    }

    [Fact]
    public void Parse_HandlesEmptyDiff()
    {
        var parsed = UnifiedDiffParser.Parse(string.Empty);
        Assert.Empty(parsed);
    }
}
