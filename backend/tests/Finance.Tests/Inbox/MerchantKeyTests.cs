using Finance.Domain.Inbox;

namespace Finance.Tests.Inbox;

public sealed class MerchantKeyTests
{
    [Fact]
    public void Card_purchase_description_and_plain_name_give_the_same_key() =>
        MerchantKey.From(null, "COMPRA 1234 SUPERMERCADO EXEMPLO 12/03")
            .ShouldBe(MerchantKey.From(null, "Supermercado Exemplo"));

    [Fact]
    public void Key_is_upper_case_without_accents_digits_or_punctuation() =>
        MerchantKey.From(null, "Pastelaria São João, Lda. 4521").ShouldBe("PASTELARIA SAO JOAO LDA");

    [Theory]
    [InlineData("COMPRA ****1234 Café Exemplo")]
    [InlineData("Compra XXXX-1234 CAFE EXEMPLO REF 998877")]
    [InlineData("PAG. 04/12 Cafe Exemplo")]
    public void Card_masks_references_and_dates_are_removed(string description) =>
        MerchantKey.From(null, description).ShouldBe("CAFE EXEMPLO");

    [Fact]
    public void Counterparty_wins_over_description() =>
        MerchantKey.From("Loja Exemplo", "COMPRA 9999 OUTRA COISA").ShouldBe("LOJA EXEMPLO");

    [Fact]
    public void Blank_counterparty_falls_back_to_description() =>
        MerchantKey.From("  ", "Loja Exemplo").ShouldBe("LOJA EXEMPLO");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1234 12/03 ****")]
    public void Nothing_left_gives_no_key(string? description) =>
        MerchantKey.From(null, description).ShouldBeNull();
}
