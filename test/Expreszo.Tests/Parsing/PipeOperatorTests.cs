using Expreszo.Ast;
using Expreszo.Parsing;

namespace Expreszo.Tests.Parsing;

/// <summary>
/// `|>` pipes a value into a callable, Elixir-style:
///   value |> fn(a, b)  ->  fn(value, a, b)
///   value |> fn        ->  fn(value)
/// It is the loosest expression operator, so everything to its left is piped
/// and combining a pipeline with anything else requires parentheses.
/// </summary>
public class PipeOperatorTests
{
    private static readonly Parser parser = new();

    private static Node Parse(string expression) =>
        PrattParser.Parse(ParserConfig.Default, expression);

    private static async Task AssertNumber(string expression, double expected)
    {
        Value v = parser.Evaluate(expression);
        await Assert.That(v).IsTypeOf<Value.Number>();
        await Assert.That(((Value.Number)v).V).IsEqualTo(expected);
    }

    // ---------- lexing ----------

    [Test]
    public async Task Tokenises_with_and_without_surrounding_whitespace()
    {
        await AssertNumber("9|>sqrt", 3d);
        await AssertNumber("9 |>sqrt", 3d);
        await AssertNumber("9|> sqrt", 3d);
        await AssertNumber("9 |> sqrt", 3d);
    }

    [Test]
    public async Task Leaves_concat_and_logical_or_untouched()
    {
        Value concat = parser.Evaluate("\"a\" | \"b\"");
        await Assert.That(concat).IsTypeOf<Value.String>();
        await Assert.That(((Value.String)concat).V).IsEqualTo("ab");

        Value or = parser.Evaluate("1 < 2 || 3 < 4");
        await Assert.That(or).IsTypeOf<Value.Boolean>();
        await Assert.That(((Value.Boolean)or).V).IsTrue();
    }

    // ---------- targets ----------

    [Test]
    public async Task Pipes_into_a_prefix_operator_function_reference()
    {
        await AssertNumber("9 |> sqrt", 3d);
        await AssertNumber("\"abc\" |> length", 3d);
    }

    [Test]
    public async Task Pipes_into_a_regular_function_reference()
    {
        await AssertNumber("[1, 2, 3] |> sum", 6d);
        await AssertNumber("[1, 2, 3] |> count", 3d);

        Value upper = parser.Evaluate("\"abc\" |> toUpper");
        await Assert.That(upper).IsTypeOf<Value.String>();
        await Assert.That(((Value.String)upper).V).IsEqualTo("ABC");
    }

    [Test]
    public async Task Splices_the_value_in_front_of_existing_arguments()
    {
        await Assert
            .That(JsonBridge.ToJsonString(parser.Evaluate("[1, 2, 3] |> filter(x => x > 1)")))
            .IsEqualTo("[2,3]");

        await Assert
            .That(JsonBridge.ToJsonString(parser.Evaluate("[1, 2, 3] |> map(x => x * 2)")))
            .IsEqualTo("[2,4,6]");
    }

    [Test]
    public async Task Pipes_into_a_lambda()
    {
        await AssertNumber("4 |> (x => x * 2)", 8d);
    }

    // ---------- chaining & precedence ----------

    [Test]
    public async Task Chains_left_to_right()
    {
        await AssertNumber("[1, 2, 3] |> filter(x => x > 1) |> map(x => x * 2) |> sum", 10d);
        await AssertNumber("9 |> sqrt |> round", 3d);
    }

    [Test]
    public async Task Pipes_the_whole_arithmetic_expression_on_its_left()
    {
        await AssertNumber("1 + 2 |> sqrt", System.Math.Sqrt(3d));
        await AssertNumber("2 * 3 |> sqrt", System.Math.Sqrt(6d));
    }

    [Test]
    public async Task Pipes_the_whole_logical_expression_on_its_left()
    {
        Value v = parser.Evaluate("true and false |> toJson");
        await Assert.That(v).IsTypeOf<Value.String>();
        await Assert.That(((Value.String)v).V).IsEqualTo("false");
    }

    [Test]
    public async Task Binds_tighter_than_assignment_and_ternary()
    {
        Value assigned = parser.Evaluate("x = \"12\" |> toNumber; x");
        await Assert.That(assigned).IsTypeOf<Value.Number>();
        await Assert.That(((Value.Number)assigned).V).IsEqualTo(12d);

        await AssertNumber("true ? 9 |> sqrt : 0", 3d);
    }

    // ---------- AST ----------

    [Test]
    public async Task Parses_to_a_binary_pipe_node()
    {
        Node n = Parse("a |> f(b)");

        await Assert.That(n).IsTypeOf<Binary>();
        var b = (Binary)n;
        await Assert.That(b.Op).IsEqualTo("|>");
        await Assert.That(b.Left).IsTypeOf<Ident>();
        await Assert.That(b.Right).IsTypeOf<Call>();
        await Assert.That(((Call)b.Right).Args.Length).IsEqualTo(1);
    }

    [Test]
    public async Task Nests_left_associatively()
    {
        var b = (Binary)Parse("a |> f |> g");

        await Assert.That(b.Op).IsEqualTo("|>");
        await Assert.That(b.Left).IsTypeOf<Binary>();
        await Assert.That(((Binary)b.Left).Op).IsEqualTo("|>");
        await Assert.That(b.Right).IsTypeOf<Ident>();
    }

    [Test]
    public async Task Gathers_the_whole_left_hand_expression()
    {
        var b = (Binary)Parse("a + b |> f");

        await Assert.That(b.Op).IsEqualTo("|>");
        await Assert.That(b.Left).IsTypeOf<Binary>();
        await Assert.That(((Binary)b.Left).Op).IsEqualTo("+");
    }

    [Test]
    public async Task Round_trips_through_ToString()
    {
        await Assert.That(parser.Parse("a |> f").ToString()).Contains("a |> f");

        const string src = "[1, 2, 3] |> filter(x => x > 1) |> sum";
        await AssertNumber(parser.Parse(src).ToString(), 5d);
    }

    [Test]
    public async Task Is_not_constant_folded_by_simplify()
    {
        await Assert.That(parser.Parse("2 |> sqrt").Simplify().ToString()).Contains("|>");
    }

    // ---------- diagnostics ----------

    [Test]
    public async Task Requires_parentheses_when_combined_with_a_binary_operator()
    {
        Action compared = () => parser.Parse("[1, 2, 3] |> count == 3");
        await Assert.That(compared).Throws<ParseException>();

        Action added = () => parser.Parse("9 |> sqrt + 1");
        await Assert.That(added).Throws<ParseException>();

        await AssertNumber("(9 |> sqrt) + 1", 4d);
    }

    [Test]
    public async Task Reports_an_unbound_target_as_a_variable_exception()
    {
        Action act = () => parser.Evaluate("1 |> nope");
        await Assert.That(act).Throws<VariableException>();
    }

    [Test]
    public async Task Reports_a_non_callable_value()
    {
        Action act = () => parser.Evaluate("1 |> 5");
        await Assert.That(act).Throws<FunctionException>();
    }

    [Test]
    public async Task Rejects_a_missing_right_hand_side()
    {
        Action trailing = () => parser.Parse("1 |>");
        await Assert.That(trailing).Throws<ParseException>();

        Action leading = () => parser.Parse("|> sqrt");
        await Assert.That(leading).Throws<ParseException>();
    }
}
