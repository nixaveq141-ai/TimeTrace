using System.Reflection;
using Xunit;

namespace TimeTrace.Tests;

public sealed class SolutionSmokeTests
{
    [Theory]
    [InlineData("TimeTrace.Core")]
    [InlineData("TimeTrace.Desktop")]
    [InlineData("TimeTrace.Models")]
    [InlineData("TimeTrace.Storage")]
    [InlineData("TimeTrace.Windows")]
    public void DesktopProjectIncludesModule(string moduleName)
    {
        var assembly = Assembly.Load(new AssemblyName(moduleName));

        Assert.Equal(moduleName, assembly.GetName().Name);
    }
}
