namespace DiCoPro.BuildingBlocks;

/// <summary>
/// Exact 128-bit decimal Philippine Peso (PHP) monetary value object rounded to 2 decimal places (centavos).
/// Floating-point types are strictly forbidden across all financial domain calculations.
/// </summary>
public readonly record struct Money : IComparable<Money>
{
    public const string DefaultCurrency = "PHP";

    private readonly string? _currency;

    public decimal Amount { get; }
    public string Currency => string.IsNullOrWhiteSpace(_currency) ? DefaultCurrency : _currency;

    private Money(decimal amount, string currency)
    {
        Amount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        _currency = string.IsNullOrWhiteSpace(currency) ? DefaultCurrency : currency.ToUpperInvariant();
    }

    public static Money Zero => new(0m, DefaultCurrency);

    public static Money Php(decimal amount) => new(amount, DefaultCurrency);

    public static Money FromCentavos(long centavos) => new(centavos / 100m, DefaultCurrency);

    public long ToCentavos() => (long)decimal.Round(Amount * 100m, 0, MidpointRounding.AwayFromZero);

    public bool IsZero => Amount == 0m;
    public bool IsPositive => Amount > 0m;
    public bool IsNegative => Amount < 0m;

    public Money Abs() => new(Math.Abs(Amount), Currency);

    public Money Negate() => new(-Amount, Currency);

    public Money MultiplyByRate(decimal rate) =>
        new(decimal.Round(Amount * rate, 2, MidpointRounding.AwayFromZero), Currency);

    public Money DivideExact(int divisor)
    {
        if (divisor <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(divisor), "Divisor must be positive.");
        }

        return new(decimal.Round(Amount / divisor, 2, MidpointRounding.AwayFromZero), Currency);
    }

    public static Money operator +(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        return new(left.Amount + right.Amount, left.Currency);
    }

    public static Money operator -(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        return new(left.Amount - right.Amount, left.Currency);
    }

    public static bool operator >(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        return left.Amount > right.Amount;
    }

    public static bool operator <(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        return left.Amount < right.Amount;
    }

    public static bool operator >=(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        return left.Amount >= right.Amount;
    }

    public static bool operator <=(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        return left.Amount <= right.Amount;
    }

    public int CompareTo(Money other)
    {
        EnsureSameCurrency(this, other);
        return Amount.CompareTo(other.Amount);
    }

    private static void EnsureSameCurrency(Money left, Money right)
    {
        if (!string.Equals(left.Currency, right.Currency, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Currency mismatch: {left.Currency} vs {right.Currency}.");
        }
    }

    public override string ToString() => $"PHP {Amount:N2}";
}
