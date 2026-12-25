using System.Collections.Generic;
using System.Linq;

namespace Goodb.SourceGeneration.Parsing.Migrations;

/// <summary>
/// The statements of a <c>sql</c> body: how many there are, and the first that would end or open a transaction. A
/// <c>;</c> ends one outside of parentheses and of the body of a trigger or of a <c>BEGIN ATOMIC</c> function.
/// </summary>
internal sealed class SqlStatements
{
    // BEGIN, COMMIT, ROLLBACK and SAVEPOINT, and the other words the databases have for them.
    private static readonly string[] TransactionWords =
    [
        "BEGIN",
        "COMMIT",
        "ROLLBACK",
        "SAVEPOINT",
        "END",
        "ABORT",
        "START",
        "RELEASE",
    ];

    private readonly bool _isPostgres;
    private string? _first;
    private int _wordCount;
    private bool _isOpen;
    private int _parentheses;
    private bool _isTrigger;
    private bool _isRoutine;
    private bool _followsBegin;
    private bool _isInBody;
    private bool _startsInBody;

    public SqlStatements(bool isPostgres) => _isPostgres = isPostgres;

    public int Count { get; private set; }

    /// <summary>Where the <c>;</c> of each statement that has one stands.</summary>
    public List<int> Ends { get; } = [];

    /// <summary>The first word of a transaction statement, in capitals, or <see langword="null"/>.</summary>
    public string? TransactionStatement { get; private set; }

    /// <summary>Where it stands.</summary>
    public int TransactionStart { get; private set; }

    /// <summary>
    /// Whether a <c>$1</c> stands where only who sends the statement could give it a value: outside of a routine and of
    /// a <c>PREPARE</c>, which have parameters of their own.
    /// </summary>
    public bool RefersToACallerParameter { get; private set; }

    public void NumberedParameter()
    {
        Token();
        RefersToACallerParameter |= !_isRoutine && !Is(_first, "PREPARE");
    }

    /// <summary>Something that is neither a word nor a <c>;</c>.</summary>
    public void Token()
    {
        Open();
        _followsBegin = false;
        _startsInBody = false;
    }

    public void Word(string word, int start, bool afterDot)
    {
        var startsStatement = !_isOpen;
        var closesBody = _isInBody && _startsInBody && Is(word, "END");
        var opensAtomic = _followsBegin && Is(word, "ATOMIC");
        Token();
        _wordCount++;

        if (startsStatement)
        {
            _first = word;

            if (TransactionWords.FirstOrDefault(x => Is(word, x)) is { } refused)
            {
                Refuse(refused, start);
            }

            return;
        }

        if (_wordCount == 2 && Is(_first, "PREPARE") && Is(word, "TRANSACTION"))
        {
            Refuse("PREPARE TRANSACTION", start);
        }

        if (closesBody)
        {
            _isInBody = false;
        }
        else if (opensAtomic)
        {
            EnterBody();
        }

        if (_isInBody || !Is(_first, "CREATE"))
        {
            return;
        }

        // CREATE [TEMP | TEMPORARY] TRIGGER
        _isTrigger |= _wordCount <= 3 && Is(word, "TRIGGER");

        // CREATE [OR REPLACE] FUNCTION | PROCEDURE
        _isRoutine |= _wordCount is 2 or 4 && (Is(word, "FUNCTION") || Is(word, "PROCEDURE"));

        if (!afterDot && Is(word, "BEGIN"))
        {
            if (_isPostgres)
            {
                _followsBegin = _isRoutine;
            }
            else if (_isTrigger)
            {
                EnterBody();
            }
        }
    }

    public void Parenthesis(char parenthesis)
    {
        Token();

        _parentheses = System.Math.Max(0, _parentheses + (parenthesis == '(' ? 1 : -1));
    }

    public void Semicolon(int position)
    {
        if (_isInBody)
        {
            _startsInBody = true;
        }
        else if (_parentheses == 0)
        {
            if (_isOpen)
            {
                Ends.Add(position);
            }

            _isOpen = false;
        }
    }

    private void Open()
    {
        if (_isOpen)
        {
            return;
        }

        _isOpen = true;
        _first = null;
        _wordCount = 0;
        _isTrigger = false;
        _isRoutine = false;
        Count++;
    }

    private void EnterBody()
    {
        _isInBody = true;
        _startsInBody = true;
    }

    private void Refuse(string statement, int start)
    {
        if (TransactionStatement is null)
        {
            TransactionStatement = statement;
            TransactionStart = start;
        }
    }

    private static bool Is(string? word, string keyword) =>
        string.Equals(word, keyword, System.StringComparison.OrdinalIgnoreCase);
}
