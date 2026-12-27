using Aloe.CommonLib;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

public sealed class AloeLoggerTests
{
    [Test]
    public void AloePaths_UsesEnvironmentInstallRootAndDefaultsWhenUnset()
    {
        var original = Environment.GetEnvironmentVariable(AloePaths.InstallRootEnvironmentVariable);
        var root = Path.Combine(Path.GetTempPath(), "aloe-install-root-" + Guid.NewGuid().ToString("N"));
        try
        {
            Environment.SetEnvironmentVariable(AloePaths.InstallRootEnvironmentVariable, root);
            var effectiveRoot = Path.GetFullPath(root);
            Assert.That(AloePaths.EffectiveInstallRoot, Is.EqualTo(effectiveRoot));
            Assert.That(AloePaths.BinDirectory, Is.EqualTo(Path.Combine(effectiveRoot, "bin")));
            Assert.That(AloePaths.ConfigDirectory, Is.EqualTo(Path.Combine(effectiveRoot, "config")));
            Assert.That(AloePaths.LogsDirectory, Is.EqualTo(Path.Combine(effectiveRoot, "logs")));
            Assert.That(AloePaths.DataDirectory, Is.EqualTo(Path.Combine(effectiveRoot, "data")));

            Environment.SetEnvironmentVariable(AloePaths.InstallRootEnvironmentVariable, "  ");
            Assert.That(AloePaths.EffectiveInstallRoot, Is.EqualTo(AloePaths.InstallRoot));
            Assert.That(AloePaths.BinDirectory, Is.EqualTo(Path.Combine(AloePaths.InstallRoot, "bin")));
            Assert.That(AloePaths.ConfigDirectory, Is.EqualTo(Path.Combine(AloePaths.InstallRoot, "config")));
            Assert.That(AloePaths.LogsDirectory, Is.EqualTo(Path.Combine(AloePaths.InstallRoot, "logs")));
            Assert.That(AloePaths.DataDirectory, Is.EqualTo(Path.Combine(AloePaths.InstallRoot, "data")));
        }
        finally
        {
            Environment.SetEnvironmentVariable(AloePaths.InstallRootEnvironmentVariable, original);
        }
    }

    [Test]
    public void Logger_WritesToConfiguredLogsDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "aloe-log-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var logger = new AloeLogger(new AloeLoggingSettings
            {
                ConsoleEnabled = false,
                FileEnabled = true,
                Directory = "logs",
                FileName = "vm-test.log",
                IncludeTimestamp = false
            }, root);

            logger.Debug("gc plan started");

            var path = Path.Combine(root, "logs", "vm-test.log");
            Assert.That(File.Exists(path), Is.True);
            Assert.That(File.ReadAllText(path), Does.Contain("[DEBUG] gc plan started"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void Logger_WaitsForAFileHeldByAnotherWriter()
    {
        var root = Path.Combine(Path.GetTempPath(), "aloe-log-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "shared.log");
            var logger = new AloeLogger(new AloeLoggingSettings { ConsoleEnabled = false, Directory = root, FileName = "shared.log" });
            var held = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            var release = Task.Run(async () => { await Task.Delay(100); held.Dispose(); });

            Assert.DoesNotThrow(() => logger.Info("after the wait"));
            Assert.DoesNotThrowAsync(() => release);
            Assert.That(File.ReadAllText(path), Does.Contain("after the wait"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void Logger_ContinuesWithoutTheFileWhenItStaysUnwritable()
    {
        var root = Path.Combine(Path.GetTempPath(), "aloe-log-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var lines = new List<string>();
            var logger = new AloeLogger(new AloeLoggingSettings { ConsoleEnabled = false, Directory = root, FileName = "held.log" })
            {
                LineWriter = lines.Add
            };
            using (new FileStream(Path.Combine(root, "held.log"), FileMode.Create, FileAccess.Write, FileShare.None))
            {
                Assert.DoesNotThrow(() => logger.Info("first"));
                Assert.DoesNotThrow(() => logger.Info("second"));
            }
            Assert.That(lines, Has.Count.EqualTo(2));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void VmSettings_LoadsLoggingDirectoryFromAloeVmJson()
    {
        var root = Path.Combine(Path.GetTempPath(), "aloe-config-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "aloevm.json");
        File.WriteAllText(path, """
        {
          "debug": true,
          "logging": {
            "directory": "custom-logs",
            "fileName": "custom.log",
            "consoleEnabled": false,
            "fileEnabled": true
          }
        }
        """);

        try
        {
            var settings = AloeVmSettings.Load(path);
            Assert.That(settings.Debug, Is.True);
            Assert.That(settings.Logging.Directory, Is.EqualTo("custom-logs"));
            Assert.That(settings.Logging.FileName, Is.EqualTo("custom.log"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // The MSI installs these files unchanged, so they must not name a folder of the build machine.
    [Test]
    public void ShippedConfigFiles_UseTheInstallRootForLogsAndData()
    {
        var source = SourceFolder();
        var original = Environment.GetEnvironmentVariable(AloePaths.InstallRootEnvironmentVariable);
        var root = Path.Combine(Path.GetTempPath(), "aloe-shipped-config-" + Guid.NewGuid().ToString("N"));
        var config = Directory.CreateDirectory(Path.Combine(root, "config")).FullName;
        try
        {
            foreach (var name in new[] { "aloec.json", "aloevm.json", "aloe2wasm.json" })
                File.Copy(Path.Combine(source, name), Path.Combine(config, name));
            Environment.SetEnvironmentVariable(AloePaths.InstallRootEnvironmentVariable, root);

            var compiler = AloeCompilerSettings.Load();
            var vm = AloeVmSettings.Load();
            var wasm = Aloe2WasmSettings.Load();

            var logs = Path.Combine(root, "logs");
            var data = Path.Combine(root, "data");
            Assert.Multiple(() =>
            {
                Assert.That(new[] { compiler.ConfigDirectory, vm.ConfigDirectory, wasm.ConfigDirectory }, Is.All.EqualTo(config));
                Assert.That(new[] { compiler.Logging.Directory, vm.Logging.Directory, wasm.Logging.Directory }, Is.All.EqualTo(logs));
                Assert.That(new[] { compiler.DataDirectory, vm.DataDirectory, wasm.DataDirectory }, Is.All.EqualTo(data));
                Assert.That(new[] { compiler.Logging.FileName, vm.Logging.FileName, wasm.Logging.FileName },
                    Is.EqualTo(new[] { "aloec.log", "aloevm.log", "aloe2wasm.log" }));
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(AloePaths.InstallRootEnvironmentVariable, original);
            Directory.Delete(root, recursive: true);
        }
    }

    private static string SourceFolder([System.Runtime.CompilerServices.CallerFilePath] string path = "") => new FileInfo(path).Directory!.Parent!.FullName;
}
