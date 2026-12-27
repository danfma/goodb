using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Tenancy;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A reference that shares a member of its owner (040). Two tenants have students with the same ids, so that a statement
/// that leaves the tenant out reads or writes the row of the other one.
/// </summary>
public sealed class SharedPartConformanceTests
{
    private static readonly StudentKey Ana = new(1, 1);
    private static readonly StudentKey Bea = new(1, 2);
    private static readonly StudentKey Carl = new(2, 1);
    private static readonly StudentKey Dina = new(2, 3);

    [Test]
    public async Task A_navigation_and_a_shape_join_on_the_tenant_too()
    {
        await Expect(
            async session =>
            {
                await session.Advise(1, Bea);

                var names = await session.NamesOfEnrollments().ToListAsync();
                var shapes = await session.ShapedEnrollments().ToListAsync();

                return
                [
                    Listed(
                        names.Select(x => $"{x.Id}:{x.Student}:{x.Mentor ?? "-"}:{x.Course ?? "-"}")
                    ),
                    Listed(
                        shapes.Select(x =>
                            $"{x.Id}:{x.Student.Name}:{x.Mentor?.Name ?? "-"}:{x.Course?.Title ?? "-"}"
                        )
                    ),
                ];
            },
            "1:ana:bea:math,2:bea:-:-,3:carl:-:arts",
            "1:ana:bea:math,2:bea:-:-,3:carl:-:arts"
        );
    }

    [Test]
    public async Task The_shared_member_of_a_reference_that_is_absent_is_not_read()
    {
        await Expect(
            async session =>
            {
                await session.Advise(1, Bea);

                var held = await session.HeldParts().ToListAsync();

                return
                [
                    Listed(
                        held.Select(x =>
                            $"{x.Id}:{x.Tenant}:{x.Student}:{Shown(x.MentorTenant)}:{Shown(x.CourseTenant)}"
                        )
                    ),
                ];
            },
            "1:1:1:1:1,2:1:2:-:-,3:2:1:-:2"
        );
    }

    [Test]
    public async Task A_comparison_compares_the_tenant()
    {
        await Expect(
            async session =>
            {
                await session.SelfAdvise(1);
                await session.Advise(2, Ana);

                return
                [
                    Listed((await session.EnrollmentsOf(Ana).ToListAsync()).Select(x => x.Id)),
                    Listed((await session.EnrollmentsOf(Carl).ToListAsync()).Select(x => x.Id)),
                    Listed((await session.EnrollmentsNotOf(Ana).ToListAsync()).Select(x => x.Id)),
                    Listed((await session.SelfAdvised().ToListAsync()).Select(x => x.Id)),
                    Listed((await session.AdvisedByAnother().ToListAsync()).Select(x => x.Id)),
                    Listed((await session.WithoutMentor().ToListAsync()).Select(x => x.Id)),
                ];
            },
            "1",
            "3",
            "2,3",
            "1",
            "2",
            "3"
        );
    }

    [Test]
    public async Task A_join_and_an_order_use_the_tenant()
    {
        await Expect(
            async session =>
            {
                await session.Enroll(4, 1, Ana, 10);

                var classmates = await session.Classmates().ToListAsync();

                return
                [
                    Listed(classmates.Select(x => $"{x.One}-{x.Other}")),
                    Listed((await session.EnrollmentsByStudent().ToListAsync()).Select(x => x.Id)),
                ];
            },
            "1-4,4-1",
            "1,4,2,3"
        );
    }

    [Test]
    public async Task A_collection_finds_the_reference_and_its_pairs()
    {
        await Expect(
            async session =>
            {
                await session.Advise(1, Bea);
                await session.AddVisit(1, Ana, 7);
                await session.AddVisit(2, Carl, 8);

                var students = await session.Students().ToListAsync();
                var courses = await session.Courses().ToListAsync();
                var one = await session.StudentsWith(1).ToListAsync();

                return
                [
                    Listed(
                        students.Select(x =>
                            $"{x.Name}:{Listed(x.Enrollments.Select(e => e.Id))}:{Listed(x.Advised.Select(e => e.Id))}:{Listed(x.Visits.Select(v => v.Code))}"
                        )
                    ),
                    Listed(
                        courses.Select(x => $"{x.Title}:{Listed(x.Enrollments.Select(e => e.Id))}")
                    ),
                    Listed(one.Select(x => x.Name)),
                ];
            },
            "ana:1::7,bea:2:1:,carl:3::8,dina:::",
            "math:1,arts:3",
            "ana,bea,carl"
        );
    }

    [Test]
    public async Task An_assignment_writes_the_columns_of_the_reference_alone()
    {
        await Expect(
            async session =>
            {
                await session.MoveEnrollment(2, Ana);
                await session.EnrollNewStudent(4, 2, 9, "eva");

                var names = await session.NamesOfEnrollments().ToListAsync();
                var held = await session.HeldParts().ToListAsync();

                return
                [
                    Listed(names.Select(x => $"{x.Id}:{x.Student}")),
                    Listed(held.Select(x => $"{x.Tenant}.{x.Student}")),
                ];
            },
            "1:ana,2:ana,3:carl,4:eva",
            "1.1,1.1,2.1,2.9"
        );
    }

    [Test]
    public async Task A_delete_takes_the_rows_of_one_tenant()
    {
        await Expect(
            async session =>
            {
                await session.DropEnrollmentsOf(Ana);

                return
                [
                    Listed((await session.EnrollmentsByStudent().ToListAsync()).Select(x => x.Id)),
                ];
            },
            "2,3"
        );
    }

    [Test]
    public async Task The_position_of_a_note_is_counted_for_the_student_of_the_tenant()
    {
        await Expect(
            async session =>
            {
                var positions = new List<int>
                {
                    await session.AddNote(1, Ana, "a"),
                    await session.AddNote(1, Ana, "b"),
                    await session.AddNote(2, Carl, "c"),
                    await session.AddNote(2, Carl, "d"),
                    await session.AddErrand(1, Ana),
                    await session.AddLooseErrand(1),
                    await session.AddErrand(2, Carl),
                    await session.AddLooseErrand(2),
                };

                var students = await session.Students().ToListAsync();

                return
                [
                    Listed(positions),
                    Listed(
                        students.Select(x =>
                            $"{x.Name}:{Listed(x.Notes.Select(n => n.Text))}:{Listed(x.Loose.Select(n => n.Position))}"
                        )
                    ),
                ];
            },
            "0,1,0,1,0,0,0,1",
            "ana:a,b:0,bea::,carl:c,d:0,dina::"
        );
    }

    [Test]
    public async Task A_unique_and_a_conflict_include_the_tenant()
    {
        await Expect(
            async session =>
            {
                await session.Attend(1, 1, Ana, 5, "first");
                await session.Attend(2, 2, Carl, 5, "other");
                await session.Attend(3, 1, Ana, 5, "again");

                var rows = await session.Attendance().ToListAsync();

                return [Listed(rows.Select(x => $"{x.Id}:{x.Student}:{x.Note}"))];
            },
            "1:ana:again,2:carl:other"
        );
    }

    [Test]
    public async Task A_key_that_holds_a_shared_reference_is_referred_to()
    {
        await Expect(
            async session =>
            {
                await session.AddVisit(1, Ana, 7);
                await session.AddVisit(2, Carl, 7);
                await session.AddStamp(1, 1, Ana, new VisitKey(1, 1, 7));
                await session.AddStamp(2, 2, Carl, new VisitKey(2, 1, 7));

                var stamps = await session.Stamps().ToListAsync();

                return [Listed(stamps.Select(x => $"{x.Id}:{x.Code}:{x.Visitor}:{x.Student}"))];
            },
            "1:7:ana:ana,2:7:carl:carl"
        );
    }

    [Test]
    public async Task A_key_that_holds_a_shared_reference_is_compared_and_copied()
    {
        await Expect(
            async session =>
            {
                await session.AddVisit(1, Ana, 7);
                await session.AddVisit(2, Carl, 7);
                await session.AddStamp(1, 1, Ana, new VisitKey(1, 1, 7));
                await session.AddStamp(2, 2, Carl, new VisitKey(2, 1, 7));
                await session.KeepVisit(1);

                var ofVisit = await session.StampsOfVisit(new VisitKey(1, 1, 7)).ToListAsync();
                var ofVisitor = await session.StampsOfVisitor(Carl).ToListAsync();

                return [Listed(ofVisit.Select(x => x.Id)), Listed(ofVisitor.Select(x => x.Id))];
            },
            "1",
            "2"
        );
    }

    [Test]
    public async Task A_part_that_is_a_reference_is_held_by_a_reference_of_the_owner()
    {
        await Expect(
            async session =>
            {
                await session.AddTenant(1);
                await session.AddTenant(2);
                await session.AddClub(1, 1, "chess");
                await session.AddClub(2, 2, "go");
                await session.JoinClub(1, 1, 1);

                var clubs = await session.Clubs().ToListAsync();

                return
                [
                    Listed(
                        clubs.Select(x =>
                            $"{x.Name}:{Listed(x.Members.Select(m => $"{m.Id}/{m.Club.Name}"))}"
                        )
                    ),
                    await Outcome(async () => await session.JoinClub(2, 1, 2)),
                ];
            },
            "chess:1/chess,go:",
            "refused"
        );
    }

    [Test]
    public async Task The_database_refuses_a_row_of_another_tenant()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await Seed(session);

            return new[]
            {
                // Tenant 1 has no student 3, which tenant 2 has.
                await Outcome(async () => await session.EnrollAlone(8, 1, Dina)),
                await Outcome(async () => await session.MoveEnrollment(1, Dina)),
                await Outcome(async () => await session.Advise(1, Dina)),
                // The courses of the other tenant, found by their id alone.
                await Outcome(async () => await session.MoveCourse(1, 20)),
                await Outcome(async () => await session.Enroll(9, 2, Carl, 10)),
                await Outcome(async () => await session.AddNote(1, Dina, "x")),
                await Outcome(async () => await session.AddVisit(1, Dina, 1)),
                // With the reference optional and absent, the tenant says nothing.
                await Outcome(async () => await session.EnrollAlone(10, 7, new StudentKey(7, 1))),
                await Outcome(async () => await session.AddLooseErrand(7)),
            };
        });

        var expected = new[]
        {
            // The tenant of the key is not that of the row, which is found before the database is asked.
            "mismatched",
            "mismatched",
            "mismatched",
            // A course is referred to by one value, which holds no tenant: the database refuses it.
            "refused",
            "refused",
            "mismatched",
            "mismatched",
            "refused",
            "accepted",
        };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    // 048: two visits of one code, of the students of the same id of two tenants.
    [Test]
    public async Task The_table_of_a_collection_holds_the_shared_part_of_the_key_of_its_owner()
    {
        await Expect(
            async session =>
            {
                await session.AddVisit(1, Ana, 5);
                await session.AddVisit(2, Carl, 5);
                await session.MarkVisit(Ana, 5, "a");
                await session.MarkVisit(Ana, 5, "b");
                await session.MarkVisit(Carl, 5, "c");

                var before = await session.MarkedVisits().ToListAsync();
                await session.EndVisit(Ana, 5);
                var after = await session.MarkedVisits().ToListAsync();

                return
                [
                    Listed(before.Select(x => $"{x.Tenant}:{x.Student}:{x.Code}:{x.Marks}")),
                    Listed(after.Select(x => $"{x.Tenant}:{x.Student}:{x.Code}:{x.Marks}")),
                ];
            },
            "1:1:5:2,2:1:5:1",
            "2:1:5:1"
        );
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

    private static string Listed<T>(IEnumerable<T> values) => string.Join(",", values);

    private static string Shown(int? value) => value is { } x ? $"{x}" : "-";

    private static async Task<string> Outcome(Func<Task> write)
    {
        try
        {
            await write();

            return "accepted";
        }
        catch (System.Data.Common.DbException)
        {
            return "refused";
        }
        catch (SharedPartMismatchException)
        {
            return "mismatched";
        }
    }
}
