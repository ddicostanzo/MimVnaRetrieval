namespace MimVnaRetrieval.Tests;

public class SmokeTests
{
    [Fact]
    public void Project_reference_resolves() => Assert.Equal("PENDING", TransferStatus.Pending);
}
