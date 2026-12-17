using DeskContainer.Windows;
using Microsoft.Win32;
using Xunit;

namespace DeskContainer.Tests;

public sealed class CrashDiagnosticsTests
{
    [Fact]
    public void ConfigurePreservesForeignKeysAndRoundTrips()
    {
        string path = $@"Software\DeskContainer.Tests-{Guid.NewGuid():N}";
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(path);
            using (var other = root.CreateSubKey("DeskContainer.Settings.exe"))
            {
                other.SetValue("DumpType", 2);
                Assert.Null(LocalDumps.Read(root));
                Assert.False(LocalDumps.Configure(root, true));
                Assert.False(LocalDumps.Configure(root, false));
                Assert.Equal(2, other.GetValue("DumpType"));
            }
            root.DeleteSubKey("DeskContainer.Settings.exe");
            Assert.False(LocalDumps.Read(root));
            Assert.True(LocalDumps.Configure(root, true));
            Assert.True(LocalDumps.Read(root));
            Assert.True(LocalDumps.Configure(root, false));
            Assert.Empty(root.GetSubKeyNames());
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, false);
        }
    }

    [Fact]
    public void RetainsFiveNewestDumpsAcrossBothPrograms()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            for (int i = 1; i <= 6; i++)
            {
                string image = i % 2 == 0 ? "DeskContainer.exe" : "DeskContainer.Settings.exe";
                string path = Path.Combine(directory, $"{image}.{i}.dmp");
                File.WriteAllText(path, "dump");
                File.SetCreationTime(path, new DateTime(2026, 12, 17, 10, 20, i));
                CrashDiagnostics.StampDumps(directory);
            }
            Assert.Equal(5, Directory.GetFiles(directory).Length);
            Assert.Empty(Directory.GetFiles(directory, "*_10-20-01.dmp"));
            Assert.Single(Directory.GetFiles(directory, "*_10-20-06.dmp"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData("DeskContainer.exe")]
    [InlineData("DeskContainer.Settings.exe")]
    public void StampRetriesLockedDumpAndNeverOverwrites(string image)
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(directory, $"{image}.123.dmp");
            string other = Path.Combine(directory, "DeskContainer.Other.exe.123.dmp");
            File.WriteAllText(other, "other");
            File.WriteAllText(path, "dump");
            using (File.Open(path, FileMode.Open, FileAccess.Write, FileShare.None))
                CrashDiagnostics.StampDumps(directory);
            Assert.True(File.Exists(path));
            string stamped = FormattableString.Invariant($"{directory}\\{image}.123_{File.GetCreationTime(path):yyyy-MM-dd_HH-mm-ss}.dmp");
            File.WriteAllText(stamped, "previous");
            CrashDiagnostics.StampDumps(directory);
            CrashDiagnostics.StampDumps(directory);
            Assert.False(File.Exists(path));
            Assert.Equal("previous", File.ReadAllText(stamped));
            Assert.True(File.Exists(other));
            Assert.Equal("dump", File.ReadAllText(Assert.Single(Directory.GetFiles(directory, Path.GetFileNameWithoutExtension(stamped) + "_*.dmp"))));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
