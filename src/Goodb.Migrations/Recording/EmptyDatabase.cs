using Goodb.Abstractions.Providers;

namespace Goodb.Migrations.Recording;

/// <summary>
/// Makes a database that has nothing and goes with its data source, for a kind of database whose statements run as what
/// it holds asks (SQLite).
/// </summary>
/// <remarks>
/// The <c>sql</c> blocks of the files run on it, only to be compared, so it has to let none of them out: it can attach no
/// database, and so neither <c>ATTACH</c> nor <c>VACUUM INTO</c> writes a file. Nobody else has it, and it is asked for
/// no lock.
/// </remarks>
internal delegate IDataSource EmptyDatabase();
