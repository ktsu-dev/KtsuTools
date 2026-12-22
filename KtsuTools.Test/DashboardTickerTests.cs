// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ktsu.IntervalAction;
using KtsuTools.Core.UI;

/// <summary>
/// The live dashboards draw their first frame themselves and then hand the same refresh to
/// IntervalAction, which ran it again straight away, so every monitor drew its first frame twice (#345).
/// </summary>
[TestClass]
public class DashboardTickerTests
{
	private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

	[TestMethod]
	public async Task TheFirstFrameIsDrawnOnceAndTheNextOneIntervalLater()
	{
		int ticks = 0;
		Stopwatch clock = Stopwatch.StartNew();
		long secondTickAt = -1;

		void Tick()
		{
			if (Interlocked.Increment(ref ticks) == 2)
			{
				Interlocked.Exchange(ref secondTickAt, clock.ElapsedMilliseconds);
			}
		}

		IntervalAction ticker = DashboardTicker.Start(Tick, Interval);
		try
		{
			Assert.AreEqual(1, Volatile.Read(ref ticks), "The first frame is drawn before Start returns.");

			await Task.Delay(Interval / 2).ConfigureAwait(false);
			Assert.AreEqual(1, Volatile.Read(ref ticks), "Nothing redraws before an interval has passed.");

			Stopwatch wait = Stopwatch.StartNew();
			while (Volatile.Read(ref ticks) < 2 && wait.Elapsed < Interval * 3)
			{
				await Task.Delay(50).ConfigureAwait(false);
			}
		}
		finally
		{
			await ticker.StopAsync().ConfigureAwait(false);
		}

		Assert.IsTrue(Volatile.Read(ref ticks) >= 2, "The dashboard keeps refreshing.");
		Assert.IsTrue(Interlocked.Read(ref secondTickAt) >= Interval.TotalMilliseconds * 0.9, $"The second frame came at {secondTickAt} ms.");
	}
}
