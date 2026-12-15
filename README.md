# static-cs

A series of analyzers, attributes, and libraries to help C# developers write clearer, more type-safe code.

## Features

Core StaticCs package: https://www.nuget.org/packages/StaticCS

### [Closed] attribute

The [Closed] attribute is used to simulate discriminated unions or "complete" enums. It can be applied to enums, classes, or records that meet certain requirements. The effect is that when you use a `Closed` type as the argument to a `switch` expression, if all cases are checked inside the arms of the switch, the "incompleteness" warning that is normally produced by the C# compiler will be suppressed.

Example:

Enums:
```C#
[Closed]
public enum CardSuit {
  Spade,
  Club,
  Heart,
  Diamond
}

int SuitsToInt(CardSuit suit) => switch {
    CardSuit.Spade => 0,
    CardSuit.Club => 1,
    CardSuit.Heart => 2,
    CardSuit.Diamond => 3
    // No warning about switch incompleteness
};
```

Records:

```C#
[Closed]
public abstract record CardSuit {
  private CardSuit() { }

  public record Spade() : CardSuit;
  public record Club() : CardSuit;
  public record Heart() : CardSuit;
  public record Diamond() : CardSuit;
}

int SuitsToInt(CardSuit suit) => switch {
    CardSuit.Spade => 0,
    CardSuit.Club => 1,
    CardSuit.Heart => 2,
    CardSuit.Diamond => 3
    // No warning about switch incompleteness
};
```

### [NoDefault] attribute

Mark a type with `[NoDefault]` to require an `unsafe` context for `default`, a `null` literal
converted to that type, or construction through an implicit parameterless struct constructor.
Allocating an array of protected elements also requires `unsafe` unless an initializer supplies
the elements or a dimension is known to be zero. The array reference itself is not protected.
Fields and auto-properties of protected types need an initializer or a direct assignment on every
normally completing constructor path unless the declaration or constructor is `unsafe`.
A struct that stores a protected value is also protected against default construction when the
analyzer can see its fields. Mark the struct itself to carry that guarantee across assemblies.

Apply `[NoDefault]` to a generic type or method's **type parameter** to let it accept protected
arguments. Its body then follows the same default-creation rules for that parameter. Inferred
arguments are checked too, and `unsafe` does not bypass this substitution rule. To use an `unsafe`
escape hatch, enable `AllowUnsafeBlocks` in your project.

```csharp
using StaticCs;

static T Identity<[NoDefault] T>(T value) => value;

Token token = Identity(new Token(42));
// Token invalid = default; // STATICCS004
unsafe
{
    Token sentinel = default;
}

[NoDefault]
public readonly struct Token(int id)
{
    public int Id { get; } = id;
}
```

This is a source-level check, not a runtime invariant. It does not verify code built without the
analyzer or trace values returned by external code. Constructor checks do not follow helper calls
or assume that an assignment inside a `try` ran before an exception reached a `catch`.

## Subpackages

### StaticCS.Async

https://www.nuget.org/packages/StaticCS.Async

A library for structured concurrency in C#. See [the Async README.md](src/Async/README.md) for more info.

### StaticCS.CsSig

An analyzer that pins a project's public API surface using `.cssig` files — ordinary C# member
declarations with no bodies. The analyzer enforces that the project's public API exactly matches the
declared signatures, in both directions (like the Roslyn Public API analyzer, but using real C#
instead of a flat text format). See [the CsSig README.md](src/CsSig/README.md) for more info.

### StaticCs.PathRoot

A handle-based filesystem API that confines relative path operations to an open directory, including
when paths contain symbolic links or are changed concurrently. See
[the PathRoot README.md](src/PathRoot/README.md) for more info.
