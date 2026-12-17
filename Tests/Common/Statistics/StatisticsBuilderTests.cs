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
using System.Linq;
using NUnit.Framework;
using QuantConnect.Data;
using QuantConnect.Statistics;

namespace QuantConnect.Tests.Common.Statistics
{
    [TestFixture]
    public class StatisticsBuilderTests
    {
        /// <summary>
        /// TradingDaysPerYear: Use like backward compatibility
        /// </summary>
        /// <remarks><see cref="Interfaces.IAlgorithmSettings.TradingDaysPerYear"></remarks>
        protected const int _tradingDaysPerYear = 252;

        [Test]
        public void MisalignedValues_ShouldThrow_DuringGeneration()
        {
            var testBenchmarkPoints = new List<ChartPoint>
            {
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 1, 16, 0, 0), DateTimeKind.Utc), 100),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 2, 16, 0, 0), DateTimeKind.Utc), 102),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 3, 16, 0, 0), DateTimeKind.Utc), 110),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 4, 16, 0, 0), DateTimeKind.Utc), 110),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 5, 16, 0, 0), DateTimeKind.Utc), 120),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 6, 16, 0, 0), DateTimeKind.Utc), 130),
            };

            var testEquityPoints = new List<ChartPoint>
            {
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2018, 12, 31, 16, 0, 0), DateTimeKind.Utc), 100000),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 1, 16, 0, 0), DateTimeKind.Utc), 100000),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 2, 16, 0, 0), DateTimeKind.Utc), 102000),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 3, 16, 0, 0), DateTimeKind.Utc), 110000),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 4, 16, 0, 0), DateTimeKind.Utc), 110000),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 5, 16, 0, 0), DateTimeKind.Utc), 120000),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 6, 16, 0, 0), DateTimeKind.Utc), 130000),
            };

            var misalignedTestPerformancePoints = new List<ChartPoint>
            {
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2018, 12, 31), DateTimeKind.Utc), 1000m * 100m),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 1, 16, 0, 0), DateTimeKind.Utc), 0.25m * 100m),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 2, 16, 0, 0), DateTimeKind.Utc), 0.02m * 100m),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 3, 16, 0, 0), DateTimeKind.Utc), 0.0784313725490196m * 100m),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 4, 16, 0, 0), DateTimeKind.Utc), 0 * 100m),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 5, 16, 0, 0), DateTimeKind.Utc), 0.090909090909090m * 100m),
                new ChartPoint(DateTime.SpecifyKind(new DateTime(2019, 1, 6, 16, 0, 0), DateTimeKind.Utc), 0.083333333333333m * 100m)
            };

            Assert.Throws<ArgumentException>(() =>
            {
                StatisticsBuilder.Generate(
                    new List<Trade>(),
                    new SortedDictionary<DateTime, decimal>(),
                    testEquityPoints.Cast<ISeriesPoint>().ToList(),
                    misalignedTestPerformancePoints.Cast<ISeriesPoint>().ToList(),
                    testBenchmarkPoints.Cast<ISeriesPoint>().ToList(),
                    new List<ISeriesPoint>(),
                    100000m,
                    0m,
                    1,
                    null,
                    "$",
                    new QuantConnect.Securities.SecurityTransactionManager(
                        null,
                        new QuantConnect.Securities.SecurityManager(new TimeKeeper(DateTime.UtcNow))),
                    new InterestRateProvider(),
                    _tradingDaysPerYear);
            }, "Misaligned values provided, but we still generate statistics");
        }

        [Test]
        public void GetSummaryIncludesBenchmarkCorrelationFromDailyReturns()
        {
            var benchmarkPrices = new decimal[] { 100m, 100m, 102m, 101m, 105m, 103m, 108m };
            var performanceReturns = new decimal[] { 0m, 0m, 2m, -1m, 3m, -2m, 4m };
            var equityPoints = new List<ISeriesPoint>();
            var benchmarkPoints = new List<ISeriesPoint>();
            var performancePoints = new List<ISeriesPoint>();

            var equity = 100000m;
            var start = new DateTime(2019, 1, 1, 16, 0, 0, DateTimeKind.Utc);
            for (var i = 0; i < benchmarkPrices.Length; i++)
            {
                var time = start.AddDays(i);
                equity *= 1 + performanceReturns[i] / 100m;
                equityPoints.Add(new ChartPoint(time, equity));
                benchmarkPoints.Add(new ChartPoint(time, benchmarkPrices[i]));
                performancePoints.Add(new ChartPoint(time, performanceReturns[i]));
            }

            var results = StatisticsBuilder.Generate(
                new List<Trade>(),
                new SortedDictionary<DateTime, decimal>(),
                equityPoints,
                performancePoints,
                benchmarkPoints,
                new List<ISeriesPoint>(),
                100000m,
                0m,
                0,
                null,
                "$",
                new QuantConnect.Securities.SecurityTransactionManager(
                    null,
                    new QuantConnect.Securities.SecurityManager(new TimeKeeper(DateTime.UtcNow))),
                new InterestRateProvider(),
                _tradingDaysPerYear);

            var expectedBenchmarkReturns = new List<double>();
            for (var i = 2; i < benchmarkPrices.Length; i++)
            {
                expectedBenchmarkReturns.Add((double)((benchmarkPrices[i] - benchmarkPrices[i - 1]) / benchmarkPrices[i - 1]));
            }
            var expectedPerformanceReturns = performanceReturns.Skip(2).Select(x => (double)(x / 100m)).ToList();
            var expectedCorrelation = MathNet.Numerics.Statistics.Correlation.Pearson(expectedPerformanceReturns, expectedBenchmarkReturns);

            Assert.IsTrue(results.Summary.TryGetValue(PerformanceMetrics.BenchmarkCorrelation, out var summaryValue));
            Assert.AreEqual(Math.Round(expectedCorrelation, 3).ToStringInvariant(), summaryValue);
            Assert.AreEqual(Math.Round((decimal)expectedCorrelation, 10), Math.Round(results.TotalPerformance.PortfolioStatistics.BenchmarkCorrelation, 10));
        }
    }
}

