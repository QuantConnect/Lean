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
using System.Collections.Generic;
using System.Linq;
using Moq;
using NodaTime;
using NUnit.Framework;
using Python.Runtime;
using QuantConnect.Data;
using QuantConnect.Data.Market;
using QuantConnect.Interfaces;
using QuantConnect.Logging;
using QuantConnect.Securities;
using QuantConnect.Tests.Engine.DataFeeds;

namespace QuantConnect.Tests.Common.Securities
{
    [TestFixture, NonParallelizable]
    public class FuncSecuritySeederTests
    {
        [TestCase(Language.CSharp, true)]
        [TestCase(Language.CSharp, false)]
        [TestCase(Language.Python, true)]
        [TestCase(Language.Python, false)]
        public void SeedSecurityTreatsOpenInterestOnlyHistoryAsMissingData(Language language, bool useOpenInterestSubclass)
        {
            var (algorithm, option) = CreateOptionAlgorithm(useOpenInterestSubclass, includeTrade: false);

            var (seeded, logs) = CaptureLogs(() => SeedWithAlgorithmMethod(algorithm, option, language, plural: false));

            Assert.IsFalse(seeded);
            Assert.AreEqual(0m, option.Price);
            Assert.IsFalse(option.HasData);
            Assert.IsNull(option.GetLastData());
            Assert.AreEqual(0m, option.OpenInterest);
            AssertUnableToSeedWithoutException(option, logs);
        }

        [TestCase(Language.CSharp, true)]
        [TestCase(Language.CSharp, false)]
        [TestCase(Language.Python, true)]
        [TestCase(Language.Python, false)]
        public void SeedSecurityWithPluralGetLastKnownPricesSeedsOpenInterestWithoutSettingPrice(Language language, bool useOpenInterestSubclass)
        {
            var (algorithm, option) = CreateOptionAlgorithm(useOpenInterestSubclass, includeTrade: false);

            var (seeded, logs) = CaptureLogs(() => SeedWithAlgorithmMethod(algorithm, option, language, plural: true));

            Assert.IsTrue(seeded);
            Assert.AreEqual(0m, option.Price);
            Assert.AreEqual(12345m, option.OpenInterest);
            AssertNoExceptionLogged(option, logs);
        }

        [TestCase(Language.CSharp, true)]
        [TestCase(Language.CSharp, false)]
        [TestCase(Language.Python, true)]
        [TestCase(Language.Python, false)]
        public void SeedSecuritySeedsOptionPriceWhenTradePresentAlongsideOpenInterest(Language language, bool useOpenInterestSubclass)
        {
            var (algorithm, option) = CreateOptionAlgorithm(useOpenInterestSubclass, includeTrade: true);

            var (seeded, logs) = CaptureLogs(() => SeedWithAlgorithmMethod(algorithm, option, language, plural: false));

            Assert.IsTrue(seeded);
            Assert.AreEqual(3m, option.Price);
            Assert.IsTrue(option.HasData);
            AssertNoExceptionLogged(option, logs);
        }

        [Test]
        public void SeedSecurityTreatsNullResultsAndNullElementsAsMissingData()
        {
            var (algorithm, option) = CreateOptionAlgorithm(useOpenInterestSubclass: true, includeTrade: false);
            var tradeBar = new TradeBar(algorithm.UtcTime.AddDays(-1), option.Symbol, 3m, 3m, 3m, 3m, 10m);

            var nullCases = new Func<bool>[]
            {
                () => new FuncSecuritySeeder((Security _) => (BaseData)null).SeedSecurity(option),
                () => new FuncSecuritySeeder((Security _) => (IEnumerable<BaseData>)null).SeedSecurity(option),
                () => new FuncSecuritySeeder((Security _) => new BaseData[] { null }).SeedSecurity(option),
                () =>
                {
                    using (Py.GIL())
                    {
                        using var module = PyModule.FromString(
                            "func_seeder_none_test",
                            "from AlgorithmImports import *\ndef seed(security):\n    return FuncSecuritySeeder(lambda _: None).seed_security(security)\n");
                        return module.InvokeMethod("seed", option.ToPython()).As<bool>();
                    }
                }
            };

            foreach (var seedCall in nullCases)
            {
                var (seeded, logs) = CaptureLogs(seedCall);

                Assert.IsFalse(seeded);
                Assert.AreEqual(0m, option.Price);
                AssertUnableToSeedWithoutException(option, logs);
            }

            var (seededWithTrade, tradeLogs) = CaptureLogs(() =>
                new FuncSecuritySeeder((Security _) => new BaseData[] { null, tradeBar }).SeedSecurity(option));

            Assert.IsTrue(seededWithTrade);
            Assert.AreEqual(3m, option.Price);
            AssertNoExceptionLogged(option, tradeLogs);
        }

        private static (AlgorithmStub Algorithm, Security Option) CreateOptionAlgorithm(bool useOpenInterestSubclass, bool includeTrade)
        {
            var timeUtc = new DateTime(2026, 12, 18, 15, 0, 0);
            var yesterdayUtc = timeUtc.AddDays(-1);

            var algorithm = new AlgorithmStub();
            algorithm.SetDateTime(timeUtc);

            var optionSymbol = Symbol.CreateOption("AAPL", Market.USA, OptionStyle.American, OptionRight.Call, 250m, new DateTime(2050, 1, 21));
            var option = algorithm.AddOptionContract(optionSymbol, Resolution.Minute);

            Tick openInterest = useOpenInterestSubclass
                ? new OpenInterest(yesterdayUtc, optionSymbol, 12345m)
                : new Tick(yesterdayUtc, optionSymbol, 12345m);

            var dataPoints = new List<BaseData>();
            if (includeTrade)
            {
                dataPoints.Add(new TradeBar(yesterdayUtc, optionSymbol, 3m, 3m, 3m, 3m, 10m));
            }
            dataPoints.Add(openInterest);

            var slices = new List<Slice> { new Slice(yesterdayUtc, dataPoints, yesterdayUtc) };
            var historyProvider = new Mock<IHistoryProvider>();
            historyProvider
                .Setup(h => h.GetHistory(It.IsAny<IEnumerable<HistoryRequest>>(), It.IsAny<DateTimeZone>()))
                .Returns(slices);
            algorithm.HistoryProvider = historyProvider.Object;

            return (algorithm, option);
        }

        private static bool SeedWithAlgorithmMethod(AlgorithmStub algorithm, Security security, Language language, bool plural)
        {
            if (language == Language.CSharp)
            {
                var seeder = plural
                    ? new FuncSecuritySeeder(algorithm.GetLastKnownPrices)
                    : new FuncSecuritySeeder(algorithm.GetLastKnownPrice);
                return seeder.SeedSecurity(security);
            }

            using (Py.GIL())
            {
                var methodName = plural ? "get_last_known_prices" : "get_last_known_price";
                using var module = PyModule.FromString(
                    $"func_seeder_test_{methodName}",
                    $"from AlgorithmImports import *\ndef seed(algo, security):\n    return FuncSecuritySeeder(algo.{methodName}).seed_security(security)\n");
                return module.InvokeMethod("seed", algorithm.ToPython(), security.ToPython()).As<bool>();
            }
        }

        private static (bool Result, List<string> Logs) CaptureLogs(Func<bool> action)
        {
            var previousLogHandler = Log.LogHandler;
            var logs = new List<string>();
            try
            {
                // Clear Log's consecutive duplicate trace suppression before capturing
                Log.LogHandler = new FunctionalLogHandler();
                Log.Trace(Guid.NewGuid().ToString());

                Log.LogHandler = new FunctionalLogHandler(logs.Add, logs.Add, logs.Add, logs.Add);
                var result = action();
                return (result, logs);
            }
            finally
            {
                Log.LogHandler = previousLogHandler;
            }
        }

        private static void AssertUnableToSeedWithoutException(Security security, List<string> logs)
        {
            AssertNoExceptionLogged(security, logs);
            var expectedMessage = Messages.FuncSecuritySeeder.UnableToSeedSecurity(security);
            Assert.IsTrue(
                logs.Any(message => message.Contains(expectedMessage, StringComparison.InvariantCulture)),
                $"Expected trace log containing '{expectedMessage}', got: {string.Join(" | ", logs)}");
        }

        private static void AssertNoExceptionLogged(Security security, List<string> logs)
        {
            var errorPrefix = Messages.FuncSecuritySeeder.UnableToSecurityPrice(security);
            var unexpected = logs
                .Where(message =>
                    message.Contains(errorPrefix, StringComparison.InvariantCulture) ||
                    message.Contains("Exception", StringComparison.InvariantCulture))
                .ToList();
            Assert.IsEmpty(unexpected, $"Unexpected exception log(s): {string.Join(" | ", unexpected)}");
        }
    }
}
