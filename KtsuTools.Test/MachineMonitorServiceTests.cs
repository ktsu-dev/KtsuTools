// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using System.Threading;
using System.Threading.Tasks;
using KtsuTools.Machine;

[TestClass]
[DoNotParallelize]
public class MachineMonitorServiceTests
{
	[TestMethod]
	public async Task RunDashboardAsyncReportsWindowsOnlyAndReturnsOneOffWindows()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The platform guard only applies off Windows.");
		}

		// Off Windows LibreHardwareMonitorLib.dll is absent from the output, so touching Computer throws
		// FileNotFoundException. The guard has to answer before anything loads it.
		using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
		MachineMonitorService service = new();
		int exit = -1;

		string output = await ConsoleCapture.CaptureAsync(async () =>
			exit = await service.RunDashboardAsync(1000, cts.Token).ConfigureAwait(false)).ConfigureAwait(false);

		Assert.AreEqual(1, exit);
		StringAssert.Contains(output, "machine-monitor requires Windows");
	}

	[TestMethod]
	public async Task RunDashboardAsyncRunsTheDashboardOnWindowsAndStopsWhenCancelled()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The hardware dashboard only runs on Windows.");
		}

		// Already cancelled, so the dashboard opens the sensors, draws once and returns. A machine that refuses
		// hardware access answers 1 with its own message; either way it must not be the off-Windows answer.
		using CancellationTokenSource cts = new();
		await cts.CancelAsync().ConfigureAwait(false);
		MachineMonitorService service = new();
		int exit = -1;

		// Opening the sensors is synchronous, so it runs on the pool to keep a stalled driver from hanging the run.
		Task<string> run = Task.Run(() => ConsoleCapture.CaptureAsync(async () =>
			exit = await service.RunDashboardAsync(1000, cts.Token).ConfigureAwait(false)));
		Task finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromMinutes(2))).ConfigureAwait(false);
		Assert.AreSame(run, finished, "The dashboard did not stop within two minutes of being cancelled.");

		string output = await run.ConfigureAwait(false);
		Assert.IsFalse(output.Contains(MachineMonitorService.WindowsOnlyMessage, StringComparison.Ordinal));
		if (exit == 0)
		{
			StringAssert.Contains(output, "Machine Monitor");
		}
		else
		{
			Assert.AreEqual(1, exit);
			StringAssert.Contains(output, "Failed to initialize hardware monitoring");
		}
	}
}
