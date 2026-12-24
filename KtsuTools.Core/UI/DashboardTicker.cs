// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Core.UI;

using ktsu.IntervalAction;

/// <summary>
/// Runs a live dashboard's refresh once now and then once per interval.
/// </summary>
/// <remarks>
/// A dashboard draws its first frame itself, inside its live region, so the frame is on screen
/// before the command waits. <see cref="IntervalAction"/> also runs its action on its first
/// polling pass, since nothing has run yet, so starting it with the same refresh drew the first
/// frame twice back to back, ignoring the refresh interval. In <c>build-monitor</c> that is two full
/// rounds of GitHub calls at startup. The ticker swallows that first scheduled run, so the second
/// frame comes one interval after the first.
/// </remarks>
public static class DashboardTicker
{
	/// <summary>Runs <paramref name="tick"/> now, then once every <paramref name="interval"/>.</summary>
	/// <param name="tick">The refresh. It runs on the caller's thread first, then on the ticker's.</param>
	/// <param name="interval">The time between refreshes.</param>
	/// <returns>The running ticker, to stop when the dashboard ends.</returns>
	public static IntervalAction Start(Action tick, TimeSpan interval)
	{
		Ensure.NotNull(tick);

		tick();

		int scheduledRuns = 0;
		return IntervalAction.Start(new IntervalActionOptions
		{
			ActionInterval = interval,
			PollingInterval = interval,
			Action = () =>
			{
				// The first scheduled run is the one IntervalAction makes straight away, which would
				// repeat the frame just drawn.
				if (Interlocked.Increment(ref scheduledRuns) > 1)
				{
					tick();
				}
			},
		});
	}
}
