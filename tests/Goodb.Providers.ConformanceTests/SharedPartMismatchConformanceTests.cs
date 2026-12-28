using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Tenancy;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A key whose shared part is not that of the row (040): the write fails with
/// <see cref="SharedPartMismatchException"/> and no row is written, whether C# or the statement finds it.
/// </summary>
public sealed class SharedPartMismatchConformanceTests
{
    private static readonly StudentKey Ana = new(1, 1);
    private static readonly StudentKey Bea = new(1, 2);
    private static readonly StudentKey Carl = new(2, 1);

    private const string Untouched = "1:1.1:-,2:1.2:-,3:2.1:-";

    [Test]
    public async Task An_insert_is_refused_whether_the_tenant_is_a_parameter_a_literal_or_computed()
    {
        await Expect(
            async session =>
                [
                    await Outcome(async () => await session.EnrollAlone(8, 1, Carl)),
                    await Outcome(async () => await session.EnrollLiteral(8, Carl)),
                    await Outcome(async () => await session.EnrollComputed(8, 1, Carl)),
                    await Outcome(async () => await session.EnrollComputed(8, 2, Carl)),
                    await Enrollments(session),
                ],
            "tenancy.Enrollment.student.tenant_id",
            "tenancy.Enrollment.student.tenant_id",
            "tenancy.Enrollment.student.tenant_id",
            "accepted",
            Untouched + ",8:2.1:-"
        );
    }

    [Test]
    public async Task An_update_compares_the_key_with_the_stored_tenant()
    {
        await Expect(
            async session =>
                [
                    await Outcome(async () => await session.MoveEnrollment(2, Carl)),
                    await Outcome(async () => await session.MoveReturning(2, Carl)),
                    await Outcome(async () => await session.Advise(1, Carl)),
                    await Enrollments(session),
                ],
            "tenancy.Enrollment.student.tenant_id",
            "tenancy.Enrollment.student.tenant_id",
            "tenancy.Enrollment.mentor.tenant_id",
            Untouched
        );
    }

    [Test]
    public async Task An_update_that_assigns_the_tenant_compares_the_key_with_the_new_one()
    {
        await Expect(
            async session =>
                [
                    await Outcome(async () => await session.MoveTo(2, 1, Carl)),
                    await Outcome(async () => await session.MoveBeside(2, 0, Carl)),
                    await Enrollments(session),
                    await Outcome(async () => await session.MoveTo(2, 2, Carl)),
                    // Row 1 has a course of its tenant, so row 2 is moved back.
                    await Outcome(async () => await session.MoveBeside(2, -1, Ana)),
                    await Enrollments(session),
                ],
            "tenancy.Enrollment.student.tenant_id",
            "tenancy.Enrollment.student.tenant_id",
            Untouched,
            "accepted",
            "accepted",
            "1:1.1:-,2:1.1:-,3:2.1:-"
        );
    }

    [Test]
    public async Task No_row_is_written_when_one_of_several_differs()
    {
        await Expect(
            async session =>
                [
                    await Outcome(async () => await session.MoveAll(Ana)),
                    await Outcome(async () => await session.MoveAll(Carl)),
                    await Outcome(async () => await session.AdviseAll(Bea)),
                    await Enrollments(session),
                ],
            "tenancy.Enrollment.student.tenant_id",
            "tenancy.Enrollment.student.tenant_id",
            "tenancy.Enrollment.mentor.tenant_id",
            Untouched
        );
    }

    [Test]
    public async Task A_transaction_in_which_a_write_is_refused_keeps_nothing_of_it()
    {
        await Expect(
            async session =>
            {
                await using var transaction = await session.BeginTransactionAsync();

                return
                [
                    await Outcome(async () => await session.MoveAll(Ana)),
                    await Enrollments(session, afterFailure: true),
                    await Outcome(async () => await transaction.CommitAsync()),
                ];
            },
            "tenancy.Enrollment.student.tenant_id",
            "-",
            "no commit"
        );
    }

    [Test]
    public async Task A_refused_write_that_returns_rows_forbids_the_commit()
    {
        await Expect(
            async session =>
            {
                await using var transaction = await session.BeginTransactionAsync();

                return
                [
                    await Outcome(async () => await session.MoveReturning(2, Carl)),
                    await Outcome(async () => await transaction.CommitAsync()),
                ];
            },
            "tenancy.Enrollment.student.tenant_id",
            "no commit"
        );
    }

    // C# finds it after the student was written.
    [Test]
    public async Task A_key_of_a_binding_refused_outside_of_a_block_forbids_the_commit()
    {
        await Expect(
            async session =>
            {
                await using var transaction = await session.BeginTransactionAsync();

                return
                [
                    await Outcome(async () =>
                        await session.EnrollNewStudentWithoutABlock(8, 1, 2, 9)
                    ),
                    await Outcome(async () => await transaction.CommitAsync()),
                ];
            },
            "tenancy.Enrollment.student.tenant_id",
            "no commit"
        );
    }

    [Test]
    public async Task A_key_of_a_binding_refused_at_a_checkpoint_undoes_the_checkpoint_alone()
    {
        await Expect(
            async session =>
            {
                await using var transaction = await session.BeginTransactionAsync();

                return
                [
                    await Outcome(async () =>
                        await session.EnrollNewStudentAtACheckpoint(8, 1, 2, 9)
                    ),
                    await Outcome(async () => await transaction.CommitAsync()),
                ];
            },
            "tenancy.Enrollment.student.tenant_id",
            "accepted"
        );
    }

    [Test]
    public async Task A_refused_write_of_a_joined_transaction_keeps_nothing_of_the_outer_one()
    {
        await Expect(
            async session =>
            {
                var outcomes = new List<string>();

                await using (var transaction = await session.BeginTransactionAsync())
                {
                    await session.MoveEnrollment(2, Ana);

                    outcomes.Add(
                        await Outcome(async () =>
                            await session.EnrollNewStudentElsewhere(8, 1, 2, 9)
                        )
                    );

                    outcomes.Add(await Outcome(async () => await transaction.CommitAsync()));
                }

                outcomes.Add(await Enrollments(session));

                return [.. outcomes];
            },
            "tenancy.Enrollment.student.tenant_id",
            "no commit",
            Untouched
        );
    }

    [Test]
    public async Task A_key_copied_from_another_reference_is_compared_and_a_missing_one_is_not()
    {
        await Expect(
            async session =>
            {
                await session.AddTransfer(1, 1, 1);
                await session.AddTransfer(2, 1, 2);
                await session.SetOrigin(1, Bea);

                return
                [
                    // The second row has no origin, so its tenant is not compared.
                    await Outcome(async () => await session.TakeOrigin()),
                    await Transferred(session),
                    await Outcome(async () => await session.SetOrigin(2, Carl)),
                    await Outcome(async () => await session.TakeOrigin()),
                    await Transferred(session),
                    await Outcome(async () => await session.SetOriginCourse(2, 20)),
                    await Outcome(async () => await session.TakeOriginCourse(2)),
                    await Outcome(async () => await session.TakeOriginCourse(1)),
                ];
            },
            "accepted",
            "1:2:2:-,2:-:-:-",
            "accepted",
            "tenancy.Transfer.student.tenant_id",
            "1:2:2:-,2:-:1:-",
            "accepted",
            "tenancy.Transfer.course.tenant_id",
            "accepted"
        );
    }

    [Test]
    public async Task A_conflict_compares_the_key_with_the_row_that_it_writes()
    {
        await Expect(
            async session =>
            {
                await session.AttendAgain(1, 1, Ana, 5, "first");

                return
                [
                    // What is inserted agrees with itself, and the stored row is of tenant 1.
                    await Outcome(async () => await session.AttendAgain(1, 2, Carl, 6, "x")),
                    await Outcome(async () => await session.AttendAgain(1, 1, Bea, 6, "x")),
                    await Outcome(async () => await session.AttendOver(1, 1, 1, Ana, 7, Carl)),
                    await Outcome(async () => await session.AttendOver(1, 1, 2, Ana, 7, Carl)),
                    await Outcome(async () => await session.Attend(2, 1, Carl, 9, "x")),
                    Listed(
                        (await session.Attendance().ToListAsync()).Select(x =>
                            $"{x.Id}:{x.Student}"
                        )
                    ),
                ];
            },
            "tenancy.Attendance.student.tenant_id",
            "accepted",
            "tenancy.Attendance.student.tenant_id",
            "accepted",
            "tenancy.Attendance.student.tenant_id",
            "1:carl"
        );
    }

    [Test]
    public async Task A_binding_is_compared_and_what_it_inserted_is_taken_back()
    {
        await Expect(
            async session =>
                [
                    await Outcome(async () => await session.EnrollNewStudentElsewhere(8, 1, 2, 9)),
                    Listed((await session.Students().ToListAsync()).Select(x => x.Name)),
                    await Enrollments(session),
                ],
            "tenancy.Enrollment.student.tenant_id",
            "ana,bea,carl,dina",
            Untouched
        );
    }

    [Test]
    public async Task Each_shared_part_of_a_key_is_compared()
    {
        await Expect(
            async session =>
            {
                await session.AddVisit(1, Ana, 7);
                await session.AddVisit(1, Bea, 7);
                await session.AddStamp(1, 1, Ana, new VisitKey(1, 1, 7));

                return
                [
                    await Outcome(async () =>
                        await session.AddStamp(2, 1, Ana, new VisitKey(1, 2, 7))
                    ),
                    await Outcome(async () => await session.Restamp(1, new VisitKey(1, 2, 7))),
                    await Outcome(async () => await session.Restamp(1, new VisitKey(2, 1, 7))),
                    await Outcome(async () => await session.Restamp(1, new VisitKey(1, 1, 7))),
                    Listed((await session.Stamps().ToListAsync()).Select(x => x.Id)),
                ];
            },
            "tenancy.Stamp.visit.student",
            "tenancy.Stamp.visit.student",
            "tenancy.Stamp.visit.tenant_id",
            "accepted",
            "1"
        );
    }

    [Test]
    public async Task A_part_that_the_key_does_not_carry_is_held_by_the_foreign_key()
    {
        await Expect(
            async session =>
            {
                await session.AddDesk(1, 1, 1);
                await session.AddDesk(1, 2, 2);
                await session.AddBooking(1, 1);

                return
                [
                    await Outcome(async () => await session.Book(1, new DeskKey(1, 1))),
                    await Outcome(async () => await session.Book(1, new DeskKey(1, 2))),
                    await Outcome(async () => await session.KeepSpare(1, new DeskKey(1, 2))),
                    await Outcome(async () => await session.TakeSpare(1)),
                    await Outcome(async () => await session.BookNewDesk(2, 1, 2)),
                    await Outcome(async () => await session.BookNewDesk(2, 1, 1)),
                ];
            },
            "accepted",
            "refused",
            "accepted",
            "refused",
            "refused",
            "accepted"
        );
    }

    // What the caller gives is compared before any row is looked for, or any conflict found.
    [Test]
    public async Task Two_values_of_the_caller_are_compared_whether_or_not_a_row_is_written()
    {
        await Expect(
            async session =>
                [
                    await Outcome(async () => await session.MoveTo(99, 1, Carl)),
                    await Outcome(async () => await session.AttendOver(1, 1, 1, Ana, 7, Carl)),
                    Listed((await session.Attendance().ToListAsync()).Select(x => x.Id)),
                ],
            "tenancy.Enrollment.student.tenant_id",
            "tenancy.Attendance.student.tenant_id",
            ""
        );
    }

    // Nothing is sent, so PostgreSQL does not end the transaction, as it does for a statement that fails.
    [Test]
    public async Task A_key_refused_by_what_the_where_fixes_leaves_the_transaction_of_the_caller_usable()
    {
        await Expect(
            async session =>
            {
                await using var transaction = await session.BeginTransactionAsync();

                return
                [
                    await Outcome(async () => await session.MoveInTenant(2, 1, Carl)),
                    await Outcome(async () => await session.MoveInFirstTenant(2, Carl)),
                    await Outcome(async () => await session.MoveOfStudent(Bea, Carl)),
                    await Enrollments(session),
                    await Outcome(async () => await session.MoveInTenant(2, 1, Ana)),
                    await Enrollments(session),
                    await Outcome(async () => await transaction.CommitAsync()),
                ];
            },
            "tenancy.Enrollment.student.tenant_id",
            "tenancy.Enrollment.student.tenant_id",
            "tenancy.Enrollment.student.tenant_id",
            Untouched,
            "accepted",
            "1:1.1:-,2:1.1:-,3:2.1:-",
            "accepted"
        );
    }

    [Test]
    public async Task A_tenant_that_the_where_reads_from_a_reference_is_compared_before_the_statement()
    {
        await Expect(
            async session =>
            {
                await session.AddTenant(1);
                await session.AddTenant(2);
                await session.AddLocker(2, 1);
                await session.AddKeyring(1, 1);

                await using var transaction = await session.BeginTransactionAsync();

                return
                [
                    await Outcome(async () => await session.TakeLocker(1, 1, new LockerKey(2, 1))),
                    await Outcome(async () => await transaction.CommitAsync()),
                ];
            },
            "tenancy.Keyring.locker.holder",
            "accepted"
        );
    }

    // The comparison comes first, as in an insert: it does not ask whether there is a row.
    [Test]
    public async Task A_key_is_compared_with_what_the_where_fixes_also_where_no_row_is_reached()
    {
        await Expect(
            async session =>
                [
                    await Outcome(async () => await session.MoveInTenant(99, 1, Carl)),
                    await Outcome(async () => await session.MoveInTenant(3, 1, Carl)),
                    await Outcome(async () => await session.MoveInTenant(99, 1, Ana)),
                    await Enrollments(session),
                ],
            "tenancy.Enrollment.student.tenant_id",
            "tenancy.Enrollment.student.tenant_id",
            "accepted",
            Untouched
        );
    }

    // Only the database knows which rows an '||' reaches.
    [Test]
    public async Task A_where_that_does_not_fix_the_tenant_leaves_the_comparison_to_the_statement()
    {
        await Expect(
            async session =>
            {
                await using var transaction = await session.BeginTransactionAsync();

                return
                [
                    await Outcome(async () => await session.MoveEither(2, 9, Carl)),
                    await Outcome(async () => await transaction.CommitAsync()),
                ];
            },
            "tenancy.Enrollment.student.tenant_id",
            "no commit"
        );
    }

    [Test]
    public async Task A_key_refused_by_the_conflict_key_of_an_upsert_leaves_the_transaction_usable()
    {
        await Expect(
            async session =>
            {
                await session.GiveLanyard(1, 1, Ana, Ana);
                await using var transaction = await session.BeginTransactionAsync();

                return
                [
                    await Outcome(async () => await session.GiveLanyard(1, 1, Ana, Carl)),
                    // No row conflicts: the comparison comes first all the same.
                    await Outcome(async () => await session.GiveLanyard(2, 1, Ana, Carl)),
                    await Outcome(async () => await session.GiveLanyard(1, 1, Ana, Bea)),
                    Listed(
                        (await session.Lanyards().ToListAsync()).Select(x => $"{x.Id}:{x.Student}")
                    ),
                    await Outcome(async () => await transaction.CommitAsync()),
                ];
            },
            "tenancy.Lanyard.student.tenant_id",
            "tenancy.Lanyard.student.tenant_id",
            "accepted",
            "1:2",
            "accepted"
        );
    }

    [Test]
    public async Task A_mismatch_without_a_list_or_from_the_database_has_no_position_and_plain_message()
    {
        const string Expected =
            "The key given to 'student' of 'tenancy.Enrollment' does not share 'tenant_id' with the row. "
            + "Nothing was written.";

        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await Seed(session);

            var csharp = await Assert
                .That(async () => await session.EnrollAlone(8, 1, Carl))
                .Throws<SharedPartMismatchException>();

            var database = await Assert
                .That(async () => await session.MoveEnrollment(2, Carl))
                .Throws<SharedPartMismatchException>();

            return new[]
            {
                $"{csharp!.Position is null}:{csharp!.Message == Expected}",
                $"{database!.Position is null}:{database!.Message == Expected}",
            };
        });

        await Assert.That(string.Join("|", postgres)).IsEqualTo("True:True|True:True");
        await Assert.That(string.Join("|", sqlite)).IsEqualTo("True:True|True:True");
    }

    private static async Task Expect(Func<ISession, Task<string[]>> read, params string[] expected)
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await Seed(session);

            return await read(session);
        });

        await Assert.That(string.Join("|", postgres)).IsEqualTo(string.Join("|", expected));
        await Assert.That(string.Join("|", sqlite)).IsEqualTo(string.Join("|", expected));
    }

    private static async Task Seed(ISession session)
    {
        await session.AddStudent(1, 1, "ana");
        await session.AddStudent(1, 2, "bea");
        await session.AddStudent(2, 1, "carl");
        await session.AddStudent(2, 3, "dina");
        await session.AddCourse(10, 1, "math");
        await session.AddCourse(20, 2, "arts");
        await session.Enroll(1, 1, Ana, 10);
        await session.EnrollAlone(2, 1, Bea);
        await session.Enroll(3, 2, Carl, 20);
    }

    private static async Task<string> Enrollments(ISession session, bool afterFailure = false)
    {
        // PostgreSQL reads nothing more in a transaction in which a statement failed.
        if (afterFailure)
        {
            return "-";
        }

        var held = await session.HeldParts().ToListAsync();

        return Listed(held.Select(x => $"{x.Id}:{x.Tenant}.{x.Student}:-"));
    }

    private static async Task<string> Transferred(ISession session)
    {
        var rows = await session.Transfers().ToListAsync();

        return Listed(
            rows.Select(x => $"{x.Id}:{Shown(x.Student)}:{Shown(x.Origin)}:{Shown(x.Course)}")
        );
    }

    private static string Listed<T>(IEnumerable<T> values) => string.Join(",", values);

    private static string Shown(int? value) => value is { } x ? $"{x}" : "-";

    private static async Task<string> Outcome(Func<Task> write)
    {
        try
        {
            await write();

            return "accepted";
        }
        catch (SharedPartMismatchException x)
        {
            return $"{x.Entity}.{x.Reference}.{x.Member}";
        }
        catch (System.Data.Common.DbException)
        {
            return "refused";
        }
        catch (InvalidOperationException)
        {
            return "no commit";
        }
    }
}
