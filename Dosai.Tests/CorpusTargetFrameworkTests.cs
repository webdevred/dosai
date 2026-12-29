using Depscan.Model;
using Xunit;

namespace Dosai.Tests;

public class CorpusTargetFrameworkTests
{
    private static MethodCalls CallTo(MethodsSlice slice, string method, string path, int line)
    {
        return Assert.Single(
            slice.MethodCalls!
            , call => call.Path == path
                && call.LineNumber == line
                && call.CalledMethod!.StartsWith(method, StringComparison.Ordinal)
        );
    }

    [SkippableFact]
    public void Net10WindowsApplication_BindsWpfTypes()
    {
        var path = CorpusLocation.PathOrSkip("SwiftList");

        var slice = Depscan.Dosai.GetMethodsSlice(path);

        Assert.Equal(["net10.0-windows"], slice.Metadata!.TargetFrameworks);
        var show = CallTo(
            slice
            , "System.Windows.MessageBox.Show("
            , "App/Views/Controls/Dialogs/CustomMessageBox.cs"
            , 28
        );
        Assert.Equal("PresentationFramework.dll", show.Module);
    }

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
