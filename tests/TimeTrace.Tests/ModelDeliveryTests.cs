using System.Net;
using System.Net.Sockets;
using TimeTrace.Core;
using TimeTrace.Desktop;
using TimeTrace.Models;
using Xunit;

namespace TimeTrace.Tests;

public sealed class ModelDeliveryTests
{
    [Fact]
    public void ReportConsentRequiresConfirmationWhenItsDestinationChanges()
    {
        var saved = new ModelProfile(ModelProvider.Cloud, "https://example.test/v1/", "report",
            CredentialId: Guid.NewGuid(), TestPassed: true) { CloudReportAllowed = true };
        Assert.False(ModelSettingsView.RequiresReportConsent(saved, saved, newKey: false));
        Assert.True(ModelSettingsView.RequiresReportConsent(saved, saved with { Endpoint = "https://other.test/v1/" }, newKey: false));
        Assert.True(ModelSettingsView.RequiresReportConsent(saved, saved with { Model = "other" }, newKey: false));
        Assert.True(ModelSettingsView.RequiresReportConsent(saved, saved with { CredentialId = null }, newKey: false));
        Assert.True(ModelSettingsView.RequiresReportConsent(saved, saved, newKey: true));
    }

    [Fact]
    public void ALoopbackAddressAloneCannotAuthorizeRealData()
    {
        using var ollama = new ManagedOllama();
        var profile = new ModelProfile(ModelProvider.Ollama, ManagedOllama.Address, "test",
            LocalOnlyConfirmed: true, TestPassed: true, ManagedLocally: true);
        Assert.Equal(ModelTestIssue.LocalUnverified,
            Assert.Throws<ModelTestException>(() => ollama.CreateActivityConnection(profile)).Issue);
    }

    [Fact]
    public async Task VerifiesOwnershipOfTheActualLoopbackConnection()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var endpoint = (IPEndPoint)listener.LocalEndpoint;
            using var client = new TcpClient(AddressFamily.InterNetwork);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await client.ConnectAsync(IPAddress.Loopback, endpoint.Port, timeout.Token);
            using var accepted = await listener.AcceptTcpClientAsync(timeout.Token);
            var clientPort = ((IPEndPoint)client.Client.LocalEndPoint!).Port;
            Assert.True(ManagedOllama.OwnsLoopbackConnection(Environment.ProcessId, endpoint.Port, clientPort));
            Assert.False(ManagedOllama.OwnsLoopbackConnection(0, endpoint.Port, clientPort));
        }
        finally { listener.Stop(); }
    }
}
