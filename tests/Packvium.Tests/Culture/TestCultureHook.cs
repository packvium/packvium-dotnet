using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Packvium.Tests.Culture;

/// <summary>
/// Makes the test host run under the culture named by <c>PACKVIUM_TEST_CULTURE</c>, before any
/// test starts. Unset, the process keeps the culture it was started with.
/// </summary>
internal static class TestCultureHook
{
    internal const string Variable = "PACKVIUM_TEST_CULTURE";

    // Runs before the first test so that no test thread is created with the wrong culture.
    [ModuleInitializer]
    internal static void Apply()
    {
        var name = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrEmpty(name))
        {
            return;
        }
        var culture = CultureInfo.GetCultureInfo(name);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }
}
