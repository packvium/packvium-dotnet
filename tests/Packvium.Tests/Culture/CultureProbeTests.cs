using System;
using System.Globalization;
using Xunit;

namespace Packvium.Tests.Culture;

/// <summary>
/// Proves the suite runs under the culture it was configured for. Asked for a culture through
/// <c>PACKVIUM_TEST_CULTURE</c>, the process must hold it with globalization data loaded: a
/// process left invariant would pass every culture-sensitive test vacuously. Not asked, it must
/// be the invariant culture the default build pins. Neither branch skips, because the ports gate
/// refuses a skipped test.
/// </summary>
public sealed class CultureProbeTests
{
    [Fact]
    public void TheProcessRunsUnderTheConfiguredCulture()
    {
        var requested = Environment.GetEnvironmentVariable(TestCultureHook.Variable);
        if (string.IsNullOrEmpty(requested))
        {
            Assert.Equal(CultureInfo.InvariantCulture.Name, CultureInfo.CurrentCulture.Name);
            return;
        }
        Assert.Equal(requested, CultureInfo.CurrentCulture.Name);
        Assert.Equal(requested, CultureInfo.CurrentUICulture.Name);
        Assert.NotEqual(CultureInfo.InvariantCulture.DisplayName, CultureInfo.CurrentCulture.DisplayName);
    }
}
