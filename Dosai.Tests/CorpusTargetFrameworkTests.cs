using Xunit;

namespace Dosai.Tests;

public class CorpusTargetFrameworkTests
{
    [SkippableFact]
    public void LargeNet10Application_KeepsItsEndpoints()
    {
        var path = CorpusLocation.PathOrSkip("btcpayserver");

        var endpoints = Depscan.Dosai.GetMethodsSlice(path).ApiEndpoints!;

        Assert.True(endpoints.Count >= 700, $"expected at least 700 of the 717 endpoints, got {endpoints.Count}");
        var revokeCurrentKey = Assert.Single(endpoints, endpoint => endpoint.MethodName == "RevokeCurrentKey");
        Assert.Equal("DELETE", revokeCurrentKey.HttpMethod);
        Assert.Equal("/api/v1/api-keys/current", revokeCurrentKey.Path);
        Assert.True(revokeCurrentKey.AuthorizationRequired);
    }
}
