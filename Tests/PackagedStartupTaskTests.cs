using System.Xml.Linq;
using Microsoft.Win32;
using PurgeWin.Services;

internal static class PackagedStartupTaskTests
{
    public static void Run(Action<string, bool> check)
    {
        var manifest = XDocument.Parse("""
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                     xmlns:desktop="http://schemas.microsoft.com/appx/manifest/desktop/windows10"
                     xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
                     xmlns:uap5="http://schemas.microsoft.com/appx/manifest/uap/windows10/5">
              <Properties><DisplayName>Package label</DisplayName></Properties>
              <Applications>
                <Application Id="App">
                  <uap:VisualElements DisplayName="App label" />
                  <Extensions>
                    <desktop:Extension Category="windows.startupTask">
                      <desktop:StartupTask TaskId="Desktop" Enabled="false" DisplayName="Desktop task" />
                    </desktop:Extension>
                    <uap5:Extension Category="windows.startupTask">
                      <uap5:StartupTask TaskId="Packaged" Enabled="true" DisplayName="ms-resource:AppName" />
                      <uap5:StartupTask TaskId="Sibling" />
                      <uap5:StartupTask TaskId="" />
                      <uap5:StartupTask TaskId="Other\Path" />
                    </uap5:Extension>
                    <uap5:Extension Category="windows.other">
                      <uap5:StartupTask TaskId="Unrelated" />
                    </uap5:Extension>
                  </Extensions>
                </Application>
                <Application Id="Classic" EntryPoint="Windows.FullTrustApplication">
                  <Extensions>
                    <uap5:Extension Category="windows.startupTask">
                      <uap5:StartupTask TaskId="ClassicTask" />
                    </uap5:Extension>
                    <uap5:Extension Category="windows.startupTask" EntryPoint="Example.Uwp">
                      <uap5:StartupTask TaskId="UwpOverride" />
                    </uap5:Extension>
                  </Extensions>
                </Application>
              </Applications>
            </Package>
            """);
        var tasks = PackagedStartupTasks.ReadManifest(manifest).ToList();
        check("Manifest discovers desktop and UAP startup tasks by category", tasks.Select(t => t.TaskId)
            .SequenceEqual(["Desktop", "Packaged", "Sibling", "ClassicTask", "UwpOverride"]));
        check("Startup tasks retain the manifest application ID and localized labels",
            tasks[1].ApplicationId == "App" && tasks[1].DisplayName == "ms-resource:AppName"
            && tasks[1].ApplicationDisplayName == "App label");
        check("A manifest default of disabled can have an enabled user state",
            tasks[0].TaskId == "Desktop" && PackagedStartupTasks.ReadEnabledState(2) == true);
        check("Startup task user and policy states preserve their enabled status",
            new[] { 0, 1, 2, 3, 4 }.Select(value => PackagedStartupTasks.ReadEnabledState(value))
                .SequenceEqual(new bool?[] { false, false, true, false, true }));
        check("Missing, malformed and unrecognized startup states stay unknown",
            new object?[] { null, "2", 7 }.All(value => PackagedStartupTasks.ReadEnabledState(value) == null));
        check("Full-trust classification follows the extension and its containing app",
            tasks.Select(task => task.IsFullTrust).SequenceEqual([true, false, false, true, false]));
        check("Only existing full-trust user states can be switched",
            new object?[] { 0, 1, 2, 3, 4, null, "2", 7 }
                .Select(value => PackagedStartupTasks.CanToggle(value, isFullTrust: true, blockedByPolicy: false))
                .SequenceEqual([true, true, true, false, false, false, false, false]));
        check("System policy and other execution models keep the packaged switch unavailable",
            !PackagedStartupTasks.CanToggle(2, isFullTrust: true, blockedByPolicy: true)
            && !PackagedStartupTasks.CanToggle(2, isFullTrust: false, blockedByPolicy: false));
        check("Only the specific Intel Graphics Software startup task is skipped",
            PackagedStartupTasks.IsExcluded("appup.intelarcsoftware_8j3eq9eme6ctt", "intelgraphicssoftwarestartup")
            && !PackagedStartupTasks.IsExcluded("AppUp.IntelArcSoftware_8j3eq9eme6ctt", "AnotherTask")
            && !PackagedStartupTasks.IsExcluded("Unrelated.Package_publisher", "IntelGraphicsSoftwareStartup"));
        check("Packaged startup identifiers resolve to friendly product names",
            PackagedStartupTasks.FriendlyDisplayName("com.overwolf.curseforge") == "CurseForge"
            && PackagedStartupTasks.FriendlyDisplayName("  com.overwolf.curseforge  ") == "CurseForge"
            && PackagedStartupTasks.FriendlyDisplayName("CurseForge") == "CurseForge"
            && PackagedStartupTasks.FriendlyDisplayName("com.vendor.my_app") == "My app"
            && PackagedStartupTasks.FriendlyDisplayName("   ") is null);
        VerifyRegistryWrite(check);
    }

    private static void VerifyRegistryWrite(Action<string, bool> check)
    {
        const string state = "State";
        const string marker = "UserEnabledStartupOnce";
        string path = $@"Software\Purge.StartupTest.{Guid.NewGuid():N}";
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree,
                RegistryOptions.Volatile);
            check("Writing refuses an unregistered task and creates no state",
                !PackagedStartupTasks.TrySetUserState(key, true) && key.ValueCount == 0);

            key.SetValue(state, 0, RegistryValueKind.DWord);
            check("Explicit enable saves both the user consent marker and the enabled state",
                PackagedStartupTasks.TrySetUserState(key, true) && key.GetValue(state) is 2
                && key.GetValue(marker) is 1 && key.GetValueKind(marker) == RegistryValueKind.DWord);
            check("Explicit disable records user disable and preserves the enable history",
                PackagedStartupTasks.TrySetUserState(key, false) && key.GetValue(state) is 1 && key.GetValue(marker) is 1);

            foreach (int policyState in new[] { 3, 4 })
            {
                key.SetValue(state, policyState, RegistryValueKind.DWord);
                check($"Writing preserves policy state {policyState}",
                    !PackagedStartupTasks.TrySetUserState(key, policyState == 3)
                    && Equals(key.GetValue(state), policyState) && key.GetValue(marker) is 1);
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKey(path, throwOnMissingSubKey: false);
        }
    }
}
