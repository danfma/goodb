using Goodb.Migrations.Authoring.Files;

namespace Goodb.Migrations.Authoring;

/// <summary>
/// <c>goodb migration create</c> (specs/031): the next migration and its line of the lock, or what keeps them from being
/// written.
/// </summary>
internal sealed class MigrationAuthor
{
    private readonly AuthoredDirectory _directory;

    public MigrationAuthor(AuthoredDirectory directory) => _directory = directory;

    public AuthoringResult Create(MigrationRequest request)
    {
        var proposal = MigrationProposal.Of(_directory.Read(), request);

        if (proposal.File is not { } file)
        {
            return new AuthoringResult(proposal.Diagnostics) { Unwritten = proposal.Unwritten };
        }

        var path = _directory.Add(file.FileName, file.Text, file.LockText);

        return new AuthoringResult(proposal.Diagnostics, path)
        {
            Undecided = proposal.Undecided,
            Unwritten = proposal.Unwritten,
        };
    }
}
