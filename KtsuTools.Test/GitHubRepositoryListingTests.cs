// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using System.Linq;
using KtsuTools.Core.Services.GitHub;
using Moq;
using Octokit;
using Octokit.Internal;

/// <summary>
/// Covers which repositories <see cref="GitHubService.GetRepositoriesAsync"/> lists for an owner.
/// <c>/users/{owner}/repos</c> lists only public repositories whatever the token, so the token's own
/// account is asked through <c>/user/repos</c>, which includes its private repositories, and archived
/// repositories, which can never have a new run, are left out (ktsu-dev/KtsuTools#307). The
/// organization and other-user paths are covered in <see cref="BuildMonitorServiceTests"/>.
/// </summary>
[TestClass]
public class GitHubRepositoryListingTests
{
	private static readonly SimpleJsonSerializer Json = new();

	private static User Account(string login, string type) =>
		Json.Deserialize<User>($$"""{"login":"{{login}}","type":"{{type}}"}""");

	private static Repository Repo(long id, string owner, string name, bool isPrivate = false, bool archived = false) =>
		Json.Deserialize<Repository>(
			$$"""
			{"id":{{id}},"name":"{{name}}","full_name":"{{owner}}/{{name}}","html_url":"https://github.com/{{owner}}/{{name}}",
			"default_branch":"main","private":{{(isPrivate ? "true" : "false")}},"archived":{{(archived ? "true" : "false")}},
			"owner":{"login":"{{owner}}"} }
			""");

	private static Mock<IGitHubClient> ClientFor(string currentLogin)
	{
		Mock<IGitHubClient> client = new() { DefaultValue = DefaultValue.Mock };
		client.Setup(c => c.User.Current()).ReturnsAsync(Account(currentLogin, "User"));
		return client;
	}

	private static async Task<string[]> ListAsync(Mock<IGitHubClient> client, string owner) =>
		[.. (await new GitHubService(client.Object).GetRepositoriesAsync(owner).ConfigureAwait(false)).Select(r => r.Name).Order(StringComparer.Ordinal)];

	[TestMethod]
	public async Task TheTokensOwnAccountListsItsPrivateRepositories()
	{
		Mock<IGitHubClient> client = ClientFor("someone");
		client.Setup(c => c.User.Get("Someone")).ReturnsAsync(Account("someone", "User"));
		client.Setup(c => c.Repository.GetAllForUser("Someone")).ReturnsAsync([Repo(1, "someone", "public")]);
		client.Setup(c => c.Repository.GetAllForCurrent()).ReturnsAsync(
		[
			Repo(1, "someone", "public"),
			Repo(2, "someone", "secret", isPrivate: true),
			Repo(3, "ktsu-dev", "org-repo", isPrivate: true),
		]);

		string[] names = await ListAsync(client, "Someone").ConfigureAwait(false);

		Assert.AreEqual("public,secret", string.Join(',', names), "The token's own private repositories are listed, and repositories it reaches through an organization are not.");
	}

	[TestMethod]
	public async Task ArchivedRepositoriesAreLeftOut()
	{
		Mock<IGitHubClient> client = ClientFor("someone");
		client.Setup(c => c.User.Get("ktsu-dev")).ReturnsAsync(Account("ktsu-dev", "Organization"));
		client.Setup(c => c.Repository.GetAllForOrg("ktsu-dev")).ReturnsAsync(
		[
			Repo(1, "ktsu-dev", "live"),
			Repo(2, "ktsu-dev", "retired", archived: true),
		]);

		string[] names = await ListAsync(client, "ktsu-dev").ConfigureAwait(false);

		Assert.AreEqual("live", string.Join(',', names));
	}
}
