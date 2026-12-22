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
*/

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using QuantConnect.Data;
using QuantConnect.Statistics;
using QuantConnect.Tests.Indicators;
using static Microsoft.FSharp.Core.ByRefKinds;

namespace QuantConnect.Tests.Common.Statistics
{
    [TestFixture]
    class PortfolioStatisticsTests
    {
        private const decimal TradeFee = 2;
        private readonly DateTime _startTime = new DateTime(2015, 08, 06, 15, 30, 0);

        /// <summary>
        /// TradingDaysPerYear: Use for backward compatibility
        /// </summary>
        /// <remarks><see cref="Interfaces.IAlgorithmSettings.TradingDaysPerYear"></remarks>
        protected const int _tradingDaysPerYear = 252;

        [Test]
        public void ITMOptionAssignment([Values] bool win)
        {
            var statistics = GetPortfolioStatistics(win, _tradingDaysPerYear, new List<double> { 0, 0 }, new List<double> { 0, 0 });

            if (win)
            {
                Assert.AreEqual(1m, statistics.WinRate);
                Assert.AreEqual(0m, statistics.LossRate);
            }
            else
            {
                Assert.AreEqual(0.5m, statistics.WinRate);
                Assert.AreEqual(0.5m, statistics.LossRate);
            }

            Assert.AreEqual(0.1173913043478260869565217391m, statistics.AverageWinRate);
            Assert.AreEqual(-0.08m, statistics.AverageLossRate);
            Assert.AreEqual(1.4673913043478260869565217388m, statistics.ProfitLossRatio);
        }


        public static IEnumerable<TestCaseData> StatisticsCases
        {
            get
            {
                yield return new TestCaseData(202, 0.00589787137120101M, 0.0767976000354244M, -3.0952570635188M, 0.167632655086644M, 0.252197874915608M);
                yield return new TestCaseData(252, 0.00735774052248839M, 0.0857772727620108M, -3.3486737318423M, 0.187233350684845M, 0.257146306116665M);
                yield return new TestCaseData(365, 0.0106570448043979M, 0.103232963748978M, -3.75507953923657M, 0.225335372429895M, 0.264390639112978M);
            }
        }

        [TestCaseSource(nameof(StatisticsCases))]
        public void ITMOptionAssignmentWithDifferentTradingDaysPerYearValue(
            int tradingDaysPerYear, decimal expectedAnnualVariance, decimal expectedAnnualStandardDeviation,
            decimal expectedSharpeRatio, decimal expectedTrackingError, decimal expectedProbabilisticSharpeRatio)
        {
            var listPerformance = new List<double> { -0.009025132, 0.003653969, 0, 0 };
            var listBenchmark = new List<double> { -0.011587791300935783, 0.00054375782787618543, 0.022165997700413956, 0.006263266301918822 };

            var statistics = GetPortfolioStatistics(true, tradingDaysPerYear, listPerformance, listBenchmark);

            Assert.AreEqual(expectedAnnualVariance, statistics.AnnualVariance);
            Assert.AreEqual(expectedAnnualStandardDeviation, statistics.AnnualStandardDeviation);
            Assert.AreEqual(expectedSharpeRatio, statistics.SharpeRatio);
            Assert.AreEqual(expectedTrackingError, statistics.TrackingError);
            Assert.AreEqual(expectedProbabilisticSharpeRatio, statistics.ProbabilisticSharpeRatio);
        }

        [Test]
        public void SharpeRatioAndProbabilisticSharpeRatioStayConsistent()
        {
            // A low-volatility asset with small positive daily returns
            var start = new DateTime(2023, 1, 1);
            var performance = new List<double>();
            var equity = new SortedDictionary<DateTime, decimal>();
            var value = 1_000_000m;
            var random = new Random(42);
            for (var i = 0; i < 500; i++)
            {
                // Random daily return drawn from a normal distribution
                var z = Math.Sqrt(-2.0 * Math.Log(1 - random.NextDouble())) * Math.Cos(2.0 * Math.PI * random.NextDouble());
                var dailyReturn = 0.00018 + 0.00016 * z;
                performance.Add(dailyReturn);
                value *= (decimal)(1 + dailyReturn);
                equity[start.AddDays(i)] = value;
            }

            PortfolioStatistics BuildStatistics(decimal riskFreeRate) => new PortfolioStatistics(
                new SortedDictionary<DateTime, decimal>(), equity, new SortedDictionary<DateTime, decimal>(),
                performance, performance, 1_000_000m,
                new ConstantRiskFreeRateInterestRateModel(riskFreeRate), _tradingDaysPerYear);

            // Without a risk-free rate both the Sharpe ratio and the PSR are high
            var grossStatistics = BuildStatistics(0m);
            Assert.Greater(grossStatistics.SharpeRatio, 0m);
            Assert.Greater(grossStatistics.ProbabilisticSharpeRatio, 0.5m);

            // A risk-free rate above the return turns the Sharpe ratio negative, and the PSR drops with it
            var excessStatistics = BuildStatistics(0.068m);
            Assert.Less(excessStatistics.SharpeRatio, 0m);
            Assert.Less(excessStatistics.ProbabilisticSharpeRatio, 0.1m);
        }

        [Test]
        public void VaRMatchesExternalData()
        {
            var externalFileName = "spy_valueatrisk.csv";
            var data = TestHelper.GetCsvFileStream(externalFileName);
            var listPerformance = new List<double>();

            var iteration = 0;
            foreach (var row in data)
            {
                if (iteration == 0)
                {
                    iteration++;
                    continue;
                }

                Parse.TryParse(row["returns"], NumberStyles.Float, out double returns);
                listPerformance.Add(returns);

                Parse.TryParse(row["VaR_99"], NumberStyles.Float, out decimal expected99);
                Parse.TryParse(row["VaR_95"], NumberStyles.Float, out decimal expected95);

                var statistics = GetPortfolioStatistics(
                    true,
                    _tradingDaysPerYear,
                    listPerformance,
                    new List<double> { 0, 0 });

                Assert.AreEqual(Math.Round(expected99, 3), statistics.ValueAtRisk99);
                Assert.AreEqual(Math.Round(expected95, 3), statistics.ValueAtRisk95);
            }
        }

        [Test]
        public void VaRIsZeroIfLessThan2Samples()
        {
            var listPerformance = new List<double> { 0.006196177273682046 };

            var statistics = GetPortfolioStatistics(
                    true,
                    _tradingDaysPerYear,
                    listPerformance,
                    new List<double> { 0, 0 });

            Assert.Zero(statistics.ValueAtRisk99);
            Assert.Zero(statistics.ValueAtRisk95);
        }

        [Test]
        public void PortfolioStatisticsDoesNotFailWhenAnnualPerformanceIsLarge()
        {
            var profitLoss = new SortedDictionary<DateTime, decimal>();
            var equity = new SortedDictionary<DateTime, decimal>();
            var portfolioTurnover = new SortedDictionary<DateTime, decimal>();
            var listPerformance = new List<double>() { 0.6281421, 2.3815, -0.620932, 0.2795571 };
            var listBenchmark = new List<double>() { -0.0015610669230773247, -0.024440492469623223, 0.008600225248460628, -0.020019532547249266 };
            var startingCapital = 100000;
            var riskFreeInterestRateModel = new InterestRateProvider();
            var tradingDaysPerYear = 252;

            Assert.DoesNotThrow(() => new PortfolioStatistics(profitLoss, equity, portfolioTurnover, listPerformance, listBenchmark, startingCapital, riskFreeInterestRateModel, tradingDaysPerYear));
        }

        [Test]
        public void PortfolioStatisticsDoesNotFailWhenAlphaExceedsDecimalRange()
        {
            var profitLoss = new SortedDictionary<DateTime, decimal>();
            var equity = new SortedDictionary<DateTime, decimal>();
            var portfolioTurnover = new SortedDictionary<DateTime, decimal>();
            // A deposit into a live account shows up as one huge daily return, which caps the annual performance at decimal.MaxValue
            var listPerformance = new List<double>() { 0.001, 0.004, 1.56, 0.002 };
            // The benchmark rises on the deposit day and falls overall, so beta is large and the benchmark term of alpha is negative
            var listBenchmark = new List<double>() { -0.004, -0.006, 0.005, -0.003 };
            var startingCapital = 100000;
            var riskFreeInterestRateModel = new InterestRateProvider();
            var tradingDaysPerYear = 252;

            var statistics = default(PortfolioStatistics);
            Assert.DoesNotThrow(() => statistics = new PortfolioStatistics(profitLoss, equity, portfolioTurnover, listPerformance, listBenchmark, startingCapital, riskFreeInterestRateModel, tradingDaysPerYear));

            Assert.AreEqual(decimal.MaxValue, statistics.Alpha);
        }

        [Test]
        public void BenchmarkCorrelationMatchesExpectedValues()
        {
            var identical = GetPortfolioStatistics(true, _tradingDaysPerYear,
                new List<double> { 0.01, -0.02, 0.03, 0.015, -0.005 },
                new List<double> { 0.01, -0.02, 0.03, 0.015, -0.005 });
            Assert.AreEqual(1m, Math.Round(identical.BenchmarkCorrelation, 10));

            var inverse = GetPortfolioStatistics(true, _tradingDaysPerYear,
                new List<double> { 0.01, -0.02, 0.03, 0.015, -0.005 },
                new List<double> { -0.01, 0.02, -0.03, -0.015, 0.005 });
            Assert.AreEqual(-1m, Math.Round(inverse.BenchmarkCorrelation, 10));

            var performance = new List<double> { 0.01, 0.02, -0.01, 0.03, 0.00 };
            var benchmark = new List<double> { 0.02, 0.01, -0.02, 0.01, 0.03 };
            var expected = (decimal)MathNet.Numerics.Statistics.Correlation.Pearson(performance, benchmark);
            var normal = GetPortfolioStatistics(true, _tradingDaysPerYear, performance, benchmark);
            Assert.AreEqual(expected, normal.BenchmarkCorrelation);
        }

        [TestCaseSource(nameof(ZeroBenchmarkCorrelationCases))]
        public void BenchmarkCorrelationDefaultsToZeroForDegenerateSeries(List<double> listPerformance, List<double> listBenchmark)
        {
            var statistics = GetPortfolioStatistics(true, _tradingDaysPerYear, listPerformance, listBenchmark);
            Assert.AreEqual(0m, statistics.BenchmarkCorrelation);
        }

        private static IEnumerable<TestCaseData> ZeroBenchmarkCorrelationCases
        {
            get
            {
                yield return new TestCaseData(new List<double>(), new List<double>()).SetName("EmptySeries");
                yield return new TestCaseData(new List<double> { 0.01 }, new List<double> { 0.01 }).SetName("SingleSample");
                yield return new TestCaseData(new List<double> { 0, 0, 0 }, new List<double> { 0.01, -0.02, 0.03 }).SetName("ZeroPerformanceVariance");
                yield return new TestCaseData(new List<double> { 0.1, 0.1, 0.1 }, new List<double> { 0.01, -0.02, 0.03 }).SetName("ConstantPerformance");
                yield return new TestCaseData(new List<double> { 0.01, -0.02, 0.03 }, new List<double> { 0.05, 0.05, 0.05 }).SetName("ConstantBenchmark");
                yield return new TestCaseData(new List<double> { 1e-154, 2e-154, 3e-154 }, new List<double> { 1e-154, 2e-154, 3e-154 }).SetName("SubnormalUnderflow");
                yield return new TestCaseData(new List<double> { 0.01, 0.02, 0.03 }, new List<double> { 0, 0 }).SetName("MismatchedLengthsWithZeroBenchmarkVariance");
            }
        }

        [Test]
        public void RetainsPortfolioStatisticsWhenRunningCapitalReachesZero()
        {
            var start = new DateTime(2024, 1, 2);
            var profitLoss = new SortedDictionary<DateTime, decimal>
            {
                { start, -100000m },
                { start.AddDays(1), 100m }
            };
            var equity = new SortedDictionary<DateTime, decimal>
            {
                { start, 100000m },
                { start.AddDays(1), 95000m },
                { start.AddDays(2), 102000m }
            };
            var listPerformance = new List<double> { 0.01, -0.05, 0.07 };
            var listBenchmark = new List<double> { 0.01, -0.02, 0.04 };

            var statistics = new PortfolioStatistics(
                profitLoss,
                equity,
                new SortedDictionary<DateTime, decimal>(),
                listPerformance,
                listBenchmark,
                100000m,
                new InterestRateProvider(),
                _tradingDaysPerYear);

            var expectedCorrelation = (decimal)MathNet.Numerics.Statistics.Correlation.Pearson(listPerformance, listBenchmark);
            Assert.AreEqual(expectedCorrelation, statistics.BenchmarkCorrelation);
            Assert.Greater(statistics.AnnualStandardDeviation, 0m);
            Assert.AreNotEqual(0m, statistics.SharpeRatio);
            Assert.Greater(statistics.Drawdown, 0m);
            Assert.AreEqual(0.5m, statistics.WinRate);
            Assert.AreEqual(0.5m, statistics.LossRate);
            Assert.AreEqual(-1m, statistics.AverageLossRate);
            Assert.AreEqual(0m, statistics.AverageWinRate);
        }

        /// <summary>
        /// Initialize and return Portfolio Statistics depending on input data
        /// </summary>
        /// <param name="win">create profitable trade or not</param>
        /// <param name="tradingDaysPerYear">amount of days per year for brokerage (e.g. crypto exchange uses 365 days)</param>
        /// <param name="listPerformance">The list of algorithm performance values</param>
        /// <param name="listBenchmark">The list of benchmark values</param>
        /// <returns>The <see cref="PortfolioStatistics"/> class represents a set of statistics calculated from equity and benchmark samples</returns>
        private PortfolioStatistics GetPortfolioStatistics(bool win, int tradingDaysPerYear, List<double> listPerformance, List<double> listBenchmark)
        {
            var trades = CreateITMOptionAssignment(win);
            var profitLoss = new SortedDictionary<DateTime, decimal>(trades.ToDictionary(x => x.ExitTime, x => x.ProfitLoss));
            var winCount = trades.Count(x => x.IsWin);
            var lossCount = trades.Count - winCount;
            return new PortfolioStatistics(profitLoss, new SortedDictionary<DateTime, decimal>(),
                new SortedDictionary<DateTime, decimal>(), listPerformance, listBenchmark, 100000,
                new InterestRateProvider(), tradingDaysPerYear, winCount, lossCount);
        }

        private List<Trade> CreateITMOptionAssignment(bool win)
        {
            var time = _startTime;

            return new List<Trade>
            {
                new Trade
                {
                    Symbols = [Symbols.SPY_C_192_Feb19_2016],
                    EntryTime = time,
                    EntryPrice = 80m,
                    Direction = TradeDirection.Long,
                    Quantity = 10,
                    ExitTime = time.AddMinutes(20),
                    ExitPrice = 0m,
                    ProfitLoss = -8000m,
                    TotalFees = TradeFee,
                    MAE = -8000m,
                    MFE = 0,
                    IsWin = win
                },
                new Trade
                {
                    Symbols =[Symbols.SPY],
                    EntryTime = time.AddMinutes(20),
                    EntryPrice = 192m,
                    Direction = TradeDirection.Long,
                    Quantity = 1000,
                    ExitTime = time.AddMinutes(30),
                    ExitPrice = 300m,
                    ProfitLoss = 10800m,
                    TotalFees = TradeFee,
                    MAE = 0,
                    MFE = 10800m,
                    IsWin = true
                },
            };
        }
    }
}
