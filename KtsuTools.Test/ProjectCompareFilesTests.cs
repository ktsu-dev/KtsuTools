// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using DiffPlex.DiffBuilder.Model;
using KtsuTools.Project;

/// <summary>
/// The comparison behind <c>project</c> → Compare Files. Two files that differ only in whitespace
/// are different files, and must not be shown as identical (#347).
/// </summary>
[TestClass]
public class ProjectCompareFilesTests
{
	[TestMethod]
	public void TrailingWhitespaceIsADifference()
	{
		SideBySideDiffModel diff = ProjectService.BuildComparison("a = 1\nb = 2\n", "a = 1   \nb = 2\n");

		Assert.AreNotEqual(ChangeType.Unchanged, diff.OldText.Lines[0].Type);
		Assert.AreNotEqual(ChangeType.Unchanged, diff.NewText.Lines[0].Type);
		Assert.AreEqual(ChangeType.Unchanged, diff.OldText.Lines[1].Type);
	}

	[TestMethod]
	public void IndentationIsADifference()
	{
		SideBySideDiffModel diff = ProjectService.BuildComparison("key:\n  child: 1\n", "key:\n    child: 1\n");

		Assert.AreEqual(ChangeType.Unchanged, diff.OldText.Lines[0].Type);
		Assert.AreNotEqual(ChangeType.Unchanged, diff.OldText.Lines[1].Type);
		Assert.AreNotEqual(ChangeType.Unchanged, diff.NewText.Lines[1].Type);
	}

	[TestMethod]
	public void IdenticalFilesHaveNoChangedLines()
	{
		SideBySideDiffModel diff = ProjectService.BuildComparison("a = 1\n", "a = 1\n");

		Assert.IsTrue(diff.OldText.Lines.All(line => line.Type == ChangeType.Unchanged));
		Assert.IsTrue(diff.NewText.Lines.All(line => line.Type == ChangeType.Unchanged));
	}
}
