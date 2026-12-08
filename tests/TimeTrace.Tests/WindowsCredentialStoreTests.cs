using TimeTrace.Windows.Security;
using Xunit;

namespace TimeTrace.Tests;

public sealed class WindowsCredentialStoreTests
{
    public static bool InteractiveCredentialTestEnabled =>
        Environment.GetEnvironmentVariable("TIMETRACE_TEST_WINDOWS_CREDENTIALS") == "1";

    [Fact(Skip = "Run in an interactive Windows account to test its credential vault.", SkipUnless = nameof(InteractiveCredentialTestEnabled))]
    public void SyntheticCredentialRoundTripsAndCanBeRemoved()
    {
        var id = $"test/{Guid.NewGuid():N}";
        var store = new WindowsCredentialStore();
        try
        {
            Assert.Null(store.Read(id));
            store.Save(id, "synthetic-fixture-甲");
            Assert.Equal("synthetic-fixture-甲", new WindowsCredentialStore().Read(id));
            store.Save(id, "synthetic-fixture-乙");
            Assert.Equal("synthetic-fixture-乙", new WindowsCredentialStore().Read(id));
            Assert.True(store.Delete(id));
            Assert.Null(store.Read(id));
            Assert.False(store.Delete(id));
        }
        finally
        {
            store.Delete(id);
        }
    }
}
