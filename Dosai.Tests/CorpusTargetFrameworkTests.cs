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
    public void OldFormatNet48Project_BindsItsFrameworkAndPackages()
    {
        var path = CorpusLocation.PathOrSkip("superputty");

        var slice = Depscan.Dosai.GetMethodsSlice(path);

        Assert.Equal(["net48"], slice.Metadata!.TargetFrameworks);
        var start = CallTo(slice, "System.Diagnostics.Process.Start(", "SuperPutty/Utils/ExternalApplications.cs", 31);
        Assert.Equal("System.dll", start.Module);
        var client = CallTo(slice, "SshClient", "SuperPutty/ctlSshNetPanel.cs", 45);
        Assert.Equal("pkg:nuget/SSH.NET@2026.0.1", client.Purl);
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
    public void NetStandardLibrary_BindsItsFrameworkAndPackages()
    {
        var path = CorpusLocation.PathOrSkip("OpenAI-API-dotnet/OpenAI_API");

        var slice = Depscan.Dosai.GetMethodsSlice(path);

        Assert.Equal(["netstandard2.0"], slice.Metadata!.TargetFrameworks);
        var send = CallTo(slice, "System.Net.Http.HttpClient.SendAsync(", "EndpointBase.cs", 133);
        Assert.Equal("netstandard.dll", send.Module);
        var serialize = CallTo(slice, "Newtonsoft.Json.JsonConvert.SerializeObject(", "EndpointBase.cs", 128);
        Assert.Equal("pkg:nuget/Newtonsoft.Json@13.0.3", serialize.Purl);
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
