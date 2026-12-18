/*
 * QUANTCONNECT.COM - Democratizing Finance, Empowering Individuals.
 * Lean Algorithmic Trading Engine v2.0. Copyright 2014 QuantConnect Corporation.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 *
*/

using System;
using NUnit.Framework;
using QuantConnect.Brokerages;
using QuantConnect.Data;
using QuantConnect.Data.Market;
using QuantConnect.Orders;
using QuantConnect.Orders.Fees;
using QuantConnect.Securities;
using QuantConnect.Securities.CurrencyConversion;
using QuantConnect.Tests.Engine.DataFeeds;

namespace QuantConnect.Tests.Common.Orders.Fees
{
    [TestFixture]
    public class Trading212FeeModelTests
    {
        private static readonly DateTime Time = new(2024, 1, 3, 15, 0, 0);

        // 10 shares at $100 => $1,000 traded.
        // FX fee 0.15% = $1.50; SEC Section 31 0.206 bps = $0.0206; FINRA TAF $0.000195/share = $0.00195.
        [Test]
        public void GetOrderFeeUsEquityBuyInAnotherCurrencyChargesFxFeeInTheAccountCurrency()
        {
            var security = CreateUsEquity(100m);
            var order = new MarketOrder(security.Symbol, 10m, Time);

            var fee = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, order));

            Assert.That(fee.Value.Amount, Is.EqualTo(1.5m));
            Assert.That(fee.Value.Currency, Is.EqualTo(Currencies.GBP));
        }

        [Test]
        public void GetOrderFeeUsEquitySellInAnotherCurrencyChargesFxAndRegulatoryFeesInTheAccountCurrency()
        {
            var security = CreateUsEquity(100m);
            var order = new MarketOrder(security.Symbol, -10m, Time);

            var fee = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, order));

            Assert.That(fee.Value.Amount, Is.EqualTo(1.52255m));
            Assert.That(fee.Value.Currency, Is.EqualTo(Currencies.GBP));
        }

        [Test]
        public void GetOrderFeeUsEquityBuyInAccountCurrencyChargesNothing()
        {
            var security = CreateUsEquity(100m, Currencies.USD);
            var order = new MarketOrder(security.Symbol, 10m, Time);

            var fee = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, order));

            Assert.That(fee.Value.Amount, Is.EqualTo(0m));
            Assert.That(fee.Value.Currency, Is.EqualTo(Currencies.USD));
        }

        [Test]
        public void GetOrderFeeUsEquitySellInAccountCurrencyChargesOnlyRegulatoryFees()
        {
            var security = CreateUsEquity(100m, Currencies.USD);
            var order = new MarketOrder(security.Symbol, -10m, Time);

            var fee = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, order));

            Assert.That(fee.Value.Amount, Is.EqualTo(0.02255m));
            Assert.That(fee.Value.Currency, Is.EqualTo(Currencies.USD));
        }

        // Before the cash book sets up the conversion there is no account currency to convert into, so
        // the fee stays in the quote currency and no FX fee is charged.
        [Test]
        public void GetOrderFeeBeforeTheConversionIsSetUpChargesTheQuoteCurrencyWithoutAnFxFee()
        {
            var security = CreateUsEquity(100m, accountCurrency: null);

            var buyFee = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, new MarketOrder(security.Symbol, 10m, Time)));
            Assert.That(buyFee.Value.Amount, Is.EqualTo(0m));
            Assert.That(buyFee.Value.Currency, Is.EqualTo(Currencies.USD));

            var sellFee = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, new MarketOrder(security.Symbol, -10m, Time)));
            Assert.That(sellFee.Value.Amount, Is.EqualTo(0.02255m));
            Assert.That(sellFee.Value.Currency, Is.EqualTo(Currencies.USD));
        }

        // FINRA caps the trading activity fee at $9.79 per trade, so a large sale is not charged the
        // uncapped per-share rate.
        [Test]
        public void GetOrderFeeCapsTheFinraTradingActivityFeePerTrade()
        {
            // 100,000 shares at $1 => the uncapped TAF would be $19.50.
            var security = CreateUsEquity(1m, Currencies.USD);
            var order = new MarketOrder(security.Symbol, -100000m, Time);

            var fee = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, order));

            // SEC Section 31 0.206 bps of $100,000 = $2.06, plus the capped $9.79 TAF.
            Assert.That(fee.Value.Amount, Is.EqualTo(11.85m));
        }

        // 50,205 shares is the largest quantity whose TAF is below the cap; one more share reaches it.
        [TestCase(50205, 9.789975)]
        [TestCase(50206, 9.79)]
        public void GetOrderFeeAppliesTheFinraTradingActivityFeeCapAtTheBoundary(decimal quantity, decimal expectedTaf)
        {
            var security = CreateUsEquity(1m, Currencies.USD);
            var order = new MarketOrder(security.Symbol, -quantity, Time);

            var fee = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, order));

            var expectedSection31 = 0.0000206m * quantity;
            Assert.That(fee.Value.Amount, Is.EqualTo(expectedSection31 + expectedTaf));
        }

        // The fee is charged once, at the completed fill, against the quantity the order has then, so
        // an amendment that moves the quantity across the cap boundary is reflected in the fee. This
        // pins the cap to the amended quantity rather than the submitted one.
        [TestCase(50000, 50300)] // 9.75 below the cap, amended to 50,300 => capped at 9.79
        [TestCase(50300, 50000)] // capped at 9.79, amended to 50,000 => back to the per-share rate
        public void GetOrderFeeAppliesTheFinraTradingActivityFeeCapToTheAmendedQuantity(decimal submittedQuantity, decimal amendedQuantity)
        {
            var security = CreateUsEquity(1m, Currencies.USD);
            var order = new MarketOrder(security.Symbol, -submittedQuantity, Time);

            order.ApplyUpdateOrderRequest(new UpdateOrderRequest(Time, order.Id, new UpdateOrderFields
            {
                Quantity = -amendedQuantity
            }));

            var fee = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, order));

            var expectedTaf = Math.Min(0.000195m * amendedQuantity, 9.79m);
            var expectedSection31 = 0.0000206m * amendedQuantity;
            Assert.That(fee.Value.Amount, Is.EqualTo(expectedSection31 + expectedTaf));

            // The submitted quantity would give a different fee, so the assertions above do pin the
            // cap to the amended quantity.
            var submittedTaf = Math.Min(0.000195m * submittedQuantity, 9.79m);
            Assert.That(expectedTaf, Is.Not.EqualTo(submittedTaf));
        }

        // The fee model is assigned to every security type by the brokerage model's security initializer
        // and is invoked outside order submission, so the other security types report no fee rather than
        // throwing, which would surface as a margin model error instead of the brokerage model's own
        // rejection of the security type.
        [TestCase(SecurityType.Crypto)]
        [TestCase(SecurityType.Option)]
        public void GetOrderFeeChargesNothingForNonEquitySecurities(SecurityType securityType)
        {
            var symbol = securityType == SecurityType.Crypto
                ? Symbol.Create("BTCUSD", SecurityType.Crypto, Market.Coinbase)
                : Symbol.CreateOption(Symbols.SPY, Market.USA, OptionStyle.American, OptionRight.Call, 150m, new DateTime(2026, 6, 20));
            var security = CreateSecurity(symbol, Currencies.USD, 100m, Currencies.USD);

            foreach (var quantity in new[] { 1m, -1m })
            {
                var order = new MarketOrder(security.Symbol, quantity, Time);

                var estimated = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, order));
                Assert.That(estimated, Is.EqualTo(OrderFee.Zero));

                var filled = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, order, 100m));
                Assert.That(filled, Is.EqualTo(OrderFee.Zero));
            }
        }


        // The fees are charged on the trade value in the instrument's quote currency, then converted
        // to the account currency. With a GBP account the order is worth GBP 800 but USD 1,000, so
        // the USD 1.50 fee is GBP 1.20.
        [Test]
        public void GetOrderFeeUsesTheQuoteCurrencyValueWhenTheAccountCurrencyDiffers()
        {
            var security = CreateUsEquity(100m, conversionRate: 0.8m);
            var order = new MarketOrder(security.Symbol, 10m, Time);

            var fee = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, order));

            Assert.That(fee.Value.Amount, Is.EqualTo(1.2m));
            Assert.That(fee.Value.Currency, Is.EqualTo(Currencies.GBP));
        }

        [Test]
        public void GetOrderFeeSettlesInTheAccountCurrency()
        {
            var algorithm = new AlgorithmStub();
            algorithm.SetAccountCurrency(Currencies.GBP, 1000m);
            var security = algorithm.AddSecurity(Symbols.AAPL);
            security.SetMarketPrice(new Tick(Time, security.Symbol, 100m, 100m));
            var portfolio = algorithm.Portfolio;
            // One USD is worth 0.8 GBP. The cash book sets this up during the backtest setup.
            portfolio.SetCash(Currencies.USD, 0m, 0.8m);
            portfolio.CashBook[Currencies.USD].CurrencyConversion =
                new ConstantCurrencyConversion(Currencies.USD, Currencies.GBP, 0.8m);

            var order = new MarketOrder(security.Symbol, 10m, Time);
            var fee = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, order));
            fee.ApplyToPortfolio(portfolio, null);

            // The 1.50 USD fee is 1.20 GBP, and no USD balance is left behind.
            Assert.That(portfolio.CashBook[Currencies.GBP].Amount, Is.EqualTo(998.8m));
            Assert.That(portfolio.CashBook[Currencies.USD].Amount, Is.EqualTo(0m));
        }

        // Only US-listed equities carry the SEC Section 31 and FINRA fees.
        [Test]
        public void GetOrderFeeNonUsEquitySellChargesOnlyTheFxFeeInTheAccountCurrency()
        {
            var security = CreateSecurity(Symbol.Create("TCS", SecurityType.Equity, Market.India), Currencies.INR, 100m, Currencies.GBP);
            var order = new MarketOrder(security.Symbol, -10m, Time);

            var fee = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, order));

            Assert.That(fee.Value.Amount, Is.EqualTo(1.5m));
            Assert.That(fee.Value.Currency, Is.EqualTo(Currencies.GBP));
        }

        // The fee model is created for the security during AddSecurity, before the cash book has set
        // up conversions, so it reads the account currency lazily at fee time. This is the default
        // USD account, where nothing is converted and no FX fee applies.
        [Test]
        public void BrokerageModelUsesTheAlgorithmUsdAccountCurrency()
        {
            var algorithm = new AlgorithmStub();
            algorithm.SetBrokerageModel(BrokerageName.Trading212);
            var security = algorithm.AddSecurity(Symbols.AAPL);
            security.SetMarketPrice(new Tick(Time, security.Symbol, 100m, 100m));
            // The cash book sets this up during the backtest setup.
            algorithm.Portfolio.CashBook[Currencies.USD].CurrencyConversion = ConstantCurrencyConversion.Identity(Currencies.USD);

            var feeModel = algorithm.BrokerageModel.GetFeeModel(security);

            var buyFee = feeModel.GetOrderFee(new OrderFeeParameters(security, new MarketOrder(security.Symbol, 10m, Time)));
            Assert.That(buyFee.Value.Amount, Is.EqualTo(0m));
            Assert.That(buyFee.Value.Currency, Is.EqualTo(Currencies.USD));

            var sellFee = feeModel.GetOrderFee(new OrderFeeParameters(security, new MarketOrder(security.Symbol, -10m, Time)));
            Assert.That(sellFee.Value.Amount, Is.EqualTo(0.02255m));
            Assert.That(sellFee.Value.Currency, Is.EqualTo(Currencies.USD));
        }

        [Test]
        public void BrokerageModelUsesTheAlgorithmGbpAccountCurrency()
        {
            var algorithm = new AlgorithmStub();
            algorithm.SetAccountCurrency(Currencies.GBP, 100000m);
            algorithm.SetBrokerageModel(BrokerageName.Trading212);
            var security = algorithm.AddSecurity(Symbols.AAPL);
            security.SetMarketPrice(new Tick(Time, security.Symbol, 100m, 100m));
            // One USD is worth 0.8 GBP. The cash book sets this up during the backtest setup.
            algorithm.Portfolio.SetCash(Currencies.USD, 0m, 0.8m);
            algorithm.Portfolio.CashBook[Currencies.USD].CurrencyConversion =
                new ConstantCurrencyConversion(Currencies.USD, Currencies.GBP, 0.8m);

            var feeModel = algorithm.BrokerageModel.GetFeeModel(security);

            var buyFee = feeModel.GetOrderFee(new OrderFeeParameters(security, new MarketOrder(security.Symbol, 10m, Time)));
            Assert.That(buyFee.Value.Amount, Is.EqualTo(1.2m));
            Assert.That(buyFee.Value.Currency, Is.EqualTo(Currencies.GBP));

            var sellFee = feeModel.GetOrderFee(new OrderFeeParameters(security, new MarketOrder(security.Symbol, -10m, Time)));
            Assert.That(sellFee.Value.Amount, Is.EqualTo(1.21804m));
            Assert.That(sellFee.Value.Currency, Is.EqualTo(Currencies.GBP));
        }

        [Test]
        public void BrokerageModelReturnsTheTrading212FeeModel()
        {
            var security = CreateUsEquity(100m);

            var feeModel = new Trading212BrokerageModel().GetFeeModel(security);

            Assert.That(feeModel, Is.InstanceOf<Trading212FeeModel>());
        }

        // A completed fill is charged on the notional it executed, not on the market price the model
        // was asked to estimate the fee at before the fill. Only US regulatory fees apply here, so the
        // fee moves with the Section 31 part of the sale value: 10 shares at $120 instead of $100 add
        // 0.206 bps of the extra $200.
        [Test]
        public void GetOrderFeeValuesAFilledOrderAtItsFillPrice()
        {
            var security = CreateUsEquity(100m, Currencies.USD);
            var order = new MarketOrder(security.Symbol, -10m, Time);

            var estimated = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, order));
            var filled = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, order, 120m));

            // Estimated at the $100 market price: SEC Section 31 $0.0206 plus TAF $0.00195.
            Assert.That(estimated.Value.Amount, Is.EqualTo(0.02255m));
            // Filled at $120: SEC Section 31 $0.02472 plus TAF $0.00195.
            Assert.That(filled.Value.Amount, Is.EqualTo(0.02667m));
            Assert.That(filled.Value.Currency, Is.EqualTo(Currencies.USD));
            Assert.That(filled.Value.Amount - estimated.Value.Amount, Is.EqualTo(0.0000206m * 200m));
        }

        // The FX fee is charged on the converted notional, so it is charged on the filled notional too:
        // 10 shares at $120 is $1,200 converted at 0.8, of which 0.15% is GBP 1.44, not the GBP 1.20 the
        // $100 market price would give.
        [Test]
        public void GetOrderFeeAppliesTheFxFeeToTheFilledNotional()
        {
            var security = CreateUsEquity(100m, conversionRate: 0.8m);
            var order = new MarketOrder(security.Symbol, 10m, Time);

            var estimated = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, order));
            var filled = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, order, 120m));

            Assert.That(estimated.Value.Amount, Is.EqualTo(1.2m));
            Assert.That(filled.Value.Amount, Is.EqualTo(1.44m));
            Assert.That(filled.Value.Currency, Is.EqualTo(Currencies.GBP));
        }

        // A missing FX rate must not zero the fee. The GBP account has no USD rate, so the fee cannot be
        // converted and is reported in the quote currency the fees are charged in, with every part still
        // charged: FX 0.15%, SEC Section 31 and the per-share FINRA TAF.
        [Test]
        public void GetOrderFeeWithoutAConversionRateReportsTheFeeInTheQuoteCurrency()
        {
            var security = CreateUsEquity(100m, conversionRate: 0m);

            var buyFee = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, new MarketOrder(security.Symbol, 10m, Time)));
            Assert.That(buyFee.Value.Amount, Is.EqualTo(1.5m));
            Assert.That(buyFee.Value.Currency, Is.EqualTo(Currencies.USD));

            // $1.50 of FX fee, $0.0206 of Section 31 and $0.00195 of TAF, all charged despite no rate.
            var sellFee = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, new MarketOrder(security.Symbol, -10m, Time)));
            Assert.That(sellFee.Value.Amount, Is.EqualTo(1.52255m));
            Assert.That(sellFee.Value.Currency, Is.EqualTo(Currencies.USD));

            // The fill price still values the trade when the rate is missing.
            var filledSellFee = new Trading212FeeModel().GetOrderFee(
                new OrderFeeParameters(security, new MarketOrder(security.Symbol, -10m, Time), 120m));
            Assert.That(filledSellFee.Value.Amount, Is.EqualTo(1.82667m));
            Assert.That(filledSellFee.Value.Currency, Is.EqualTo(Currencies.USD));
        }

        // A USD account trading a USD instrument is charged the same fee before and at the fill, as long
        // as the fill price matches the market price the estimate was made at.
        [Test]
        public void GetOrderFeeInTheAccountCurrencyIgnoresAMatchingFillPrice()
        {
            var security = CreateUsEquity(100m, Currencies.USD);
            var sellOrder = new MarketOrder(security.Symbol, -10m, Time);

            var estimated = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, sellOrder));
            var filled = new Trading212FeeModel().GetOrderFee(new OrderFeeParameters(security, sellOrder, 100m));

            Assert.That(estimated.Value.Amount, Is.EqualTo(0.02255m));
            Assert.That(filled.Value.Amount, Is.EqualTo(estimated.Value.Amount));
            Assert.That(filled.Value.Currency, Is.EqualTo(Currencies.USD));

            var buyFee = new Trading212FeeModel().GetOrderFee(
                new OrderFeeParameters(security, new MarketOrder(security.Symbol, 10m, Time), 100m));
            Assert.That(buyFee.Value.Amount, Is.EqualTo(0m));
            Assert.That(buyFee.Value.Currency, Is.EqualTo(Currencies.USD));
        }

        /// <summary>
        /// Creates a US equity priced in USD. The default account currency is GBP, so the conversion
        /// is set up the way the cash book does it. Pass <c>null</c> to leave it unset.
        /// </summary>
        private static Security CreateUsEquity(decimal price, string accountCurrency = Currencies.GBP, decimal conversionRate = 1m)
        {
            return CreateSecurity(Symbol.Create("AAPL", SecurityType.Equity, Market.USA), Currencies.USD, price, accountCurrency, conversionRate);
        }

        private static Security CreateSecurity(Symbol symbol, string quoteCurrency, decimal price, string accountCurrency, decimal conversionRate = 1m)
        {
            var config = new SubscriptionDataConfig(typeof(TradeBar), symbol, Resolution.Minute,
                TimeZones.Utc, TimeZones.Utc, true, true, false);

            var cash = new Cash(quoteCurrency, 0, conversionRate);
            if (accountCurrency == quoteCurrency)
            {
                cash.CurrencyConversion = ConstantCurrencyConversion.Identity(quoteCurrency);
            }
            else if (accountCurrency != null)
            {
                cash.CurrencyConversion = new ConstantCurrencyConversion(quoteCurrency, accountCurrency, conversionRate);
            }

            var security = new Security(
                SecurityExchangeHours.AlwaysOpen(TimeZones.Utc),
                config,
                cash,
                SymbolProperties.GetDefault(quoteCurrency),
                ErrorCurrencyConverter.Instance,
                RegisteredSecurityDataTypesProvider.Null,
                new SecurityCache());

            security.SetMarketPrice(new Tick(Time, symbol, price, price));
            return security;
        }
    }
}
