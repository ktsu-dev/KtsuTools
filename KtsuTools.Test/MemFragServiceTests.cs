// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using System.ComponentModel;
using System.Diagnostics;
using KtsuTools.MemFrag;

[TestClass]
public class MemFragServiceTests
{
	/// <summary>Starts a child that idles until it is killed, on every platform the tests run on.</summary>
	private static Process StartIdleChild()
	{
		ProcessStartInfo startInfo = OperatingSystem.IsWindows()
			? new("ping", "-n 60 127.0.0.1")
			: new("sleep", "60");
		startInfo.UseShellExecute = false;
		startInfo.RedirectStandardOutput = true;
		startInfo.CreateNoWindow = true;

		return Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the child process.");
	}

	/// <summary>
	/// Captures the console with a height, since the live display crops its table to one and the
	/// captured console has no terminal to measure.
	/// </summary>
	private static Task<string> CaptureLiveAsync(Func<Task> action) =>
		ConsoleCapture.CaptureAsync(() =>
		{
			Spectre.Console.AnsiConsole.Console.Profile.Height = 100;
			return action();
		});

	[TestMethod]
	[DoNotParallelize]
	public async Task MonitorReportsAndFailsWhenTheTargetExits()
	{
		using Process child = StartIdleChild();
		using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));

		int exit = 0;
		string output = await CaptureLiveAsync(async () =>
		{
			Task<int> monitor = new MemFragService().MonitorAsync(child.Id, refreshIntervalMs: 100, timeout.Token);
			await Task.Delay(500).ConfigureAwait(false);
			child.Kill();
			exit = await monitor.ConfigureAwait(false);
		}).ConfigureAwait(false);

		Assert.IsFalse(timeout.IsCancellationRequested, "The monitor should stop on its own when the target exits.");
		Assert.AreEqual(1, exit, output);
		StringAssert.Contains(output, "Process has exited.");
	}

	[TestMethod]
	[DoNotParallelize]
	public async Task MonitorSucceedsWhenCancelledWhileTheTargetRuns()
	{
		using Process child = StartIdleChild();
		using CancellationTokenSource cancel = new();

		int exit = -1;
		string output;
		try
		{
			output = await CaptureLiveAsync(async () =>
			{
				Task<int> monitor = new MemFragService().MonitorAsync(child.Id, refreshIntervalMs: 100, cancel.Token);
				await Task.Delay(500).ConfigureAwait(false);
				await cancel.CancelAsync().ConfigureAwait(false);
				exit = await monitor.ConfigureAwait(false);
			}).ConfigureAwait(false);
		}
		finally
		{
			child.Kill();
		}

		Assert.AreEqual(0, exit, output);
		Assert.IsFalse(output.Contains("Process has exited.", StringComparison.Ordinal), output);
	}

	[TestMethod]
	[DoNotParallelize]
	public async Task ScanGivesNoFragmentationVerdictForAProcessWithALargeReserveAndASmallCommit()
	{
		// The test host is the issue's idle .NET process: the GC reserves far more address space than
		// it commits, which the old Private / Virtual ratio reported as "Critical fragmentation".
		using Process self = Process.GetCurrentProcess();
		Assert.IsGreaterThan(self.PrivateMemorySize64 * 4, self.VirtualMemorySize64, "Precondition: the test host reserves much more than it commits.");

		int exitCode = -1;
		string output = await ConsoleCapture.CaptureAsync(async () =>
			exitCode = await MemFragService.ScanProcessAsync(self).ConfigureAwait(false)).ConfigureAwait(false);

		Assert.AreEqual(0, exitCode, output);
		Assert.DoesNotContain("Critical fragmentation", output);
		Assert.DoesNotContain("High fragmentation", output);
		Assert.DoesNotContain("Fragmentation Index", output);
		Assert.DoesNotContain("Memory Efficiency", output);
		Assert.Contains("Virtual Memory", output);
	}

	[TestMethod]
	public void HasExitedTellsARunningProcessFromAnExitedOne()
	{
		using Process child = StartIdleChild();
		Assert.IsFalse(MemFragService.HasExited(child));

		child.Kill();
		child.WaitForExit();
		Assert.IsTrue(MemFragService.HasExited(child));
	}

	[TestMethod]
	public void HasExitedCountsAProcessThatCannotBeAskedAsExited()
	{
		using Process unstarted = new();

		Assert.IsTrue(MemFragService.HasExited(unstarted));
	}

	[TestMethod]
	public void OnlyFailuresFromAGoneProcessCountAsAnExit()
	{
		using Process child = StartIdleChild();
		try
		{
			Assert.IsTrue(MemFragService.IsExitFailure(new InvalidOperationException(), child));
			Assert.IsFalse(MemFragService.IsExitFailure(new Win32Exception(5), child), "A running process's Win32 error is not an exit.");
			Assert.IsFalse(MemFragService.IsExitFailure(new FormatException(), child));
		}
		finally
		{
			child.Kill();
			child.WaitForExit();
		}

		Assert.IsTrue(MemFragService.IsExitFailure(new Win32Exception(3), child), "A Win32 error from an exited process is an exit.");
	}
}
