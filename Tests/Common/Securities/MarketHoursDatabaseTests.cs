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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NUnit.Framework;
using QuantConnect.Configuration;
using QuantConnect.Securities;
using QuantConnect.Securities.Option;

namespace QuantConnect.Tests.Common.Securities
{
    [TestFixture]
    public class MarketHoursDatabaseTests
    {
        /// <summary>
        /// Entries written before this year still carry early closes and late opens on days the
        /// exchange never trades, so <see cref="EarlyClosesAndLateOpensFallOnTradingDays"/> only
        /// sweeps the years built under that rule.
        /// </summary>
        private const int FirstAuditedCalendarYear = 2026;

        [SetUp]
        public void Setup()
        {
            MarketHoursDatabase.Reset();
        }

        [TearDown]
        public void TearDown()
        {
            MarketHoursDatabase.Reset();
        }

        [Test]
        public void InitializesFromFile()
        {
            string file = Path.Combine("TestData", "SampleMarketHoursDatabase.json");
            var exchangeHours = GetMarketHoursDatabase(file);

            Assert.AreEqual(3, exchangeHours.ExchangeHoursListing.Count);
        }

        [Test]
        public void RetrievesExchangeHoursWithAndWithoutSymbol()
        {
            string file = Path.Combine("TestData", "SampleMarketHoursDatabase.json");
            var exchangeHours = GetMarketHoursDatabase(file);

            var hours = exchangeHours.GetExchangeHours(Market.USA, Symbols.SPY, SecurityType.Equity);
            Assert.IsNotNull(hours);

            Assert.AreEqual(hours, exchangeHours.GetExchangeHours(Market.USA, null, SecurityType.Equity));
        }

        [Test]
        public void CorrectlyReadsClosedAllDayHours()
        {
            string file = Path.Combine("TestData", "SampleMarketHoursDatabase.json");
            var exchangeHours = GetMarketHoursDatabase(file);

            var hours = exchangeHours.GetExchangeHours(Market.USA, null, SecurityType.Equity);
            Assert.IsNotNull(hours);

            Assert.IsTrue(hours.MarketHours[DayOfWeek.Saturday].IsClosedAllDay);
        }

        [Test]
        public void CorrectlyReadsOpenAllDayHours()
        {
            string file = Path.Combine("TestData", "SampleMarketHoursDatabase.json");
            var exchangeHours = GetMarketHoursDatabase(file);

            var hours = exchangeHours.GetExchangeHours(Market.FXCM, null, SecurityType.Forex);
            Assert.IsNotNull(hours);

            Assert.IsTrue(hours.MarketHours[DayOfWeek.Monday].IsOpenAllDay);
        }

        [Test]
        public void InitializesFromDataFolder()
        {
            var provider = MarketHoursDatabase.FromDataFolder();
            Assert.AreNotEqual(0, provider.ExchangeHoursListing.Count);
        }

        [Test]
        public void CorrectlyReadsUsEquityMarketHours()
        {
            string file = Path.Combine("TestData", "SampleMarketHoursDatabase.json");
            var exchangeHours = GetMarketHoursDatabase(file);

            var equityHours = exchangeHours.GetExchangeHours(Market.USA, null, SecurityType.Equity);
            foreach (var day in equityHours.MarketHours.Keys)
            {
                var marketHours = equityHours.MarketHours[day];
                if (day == DayOfWeek.Saturday || day == DayOfWeek.Sunday)
                {
                    Assert.IsTrue(marketHours.IsClosedAllDay);
                    continue;
                }
                Assert.AreEqual(new TimeSpan(4, 0, 0), marketHours.GetMarketOpen(TimeSpan.Zero, true));
                Assert.AreEqual(new TimeSpan(9, 30, 0), marketHours.GetMarketOpen(TimeSpan.Zero, false));
                Assert.AreEqual(new TimeSpan(16, 0, 0), marketHours.GetMarketClose(TimeSpan.Zero, false));
                Assert.AreEqual(new TimeSpan(20, 0, 0), marketHours.GetMarketClose(TimeSpan.Zero, true));
            }
        }

        [Test]
        public void CorrectlyReadsUsEquityEarlyCloses()
        {
            string file = Path.Combine("TestData", "SampleMarketHoursDatabase.json");
            var exchangeHours = GetMarketHoursDatabase(file);

            var equityHours = exchangeHours.GetExchangeHours(Market.USA, null, SecurityType.Equity);
            Assert.AreNotEqual(0, equityHours.EarlyCloses.Count);

            var date = new DateTime(2016, 11, 25);
            var earlyCloseTime = new TimeSpan(13, 0, 0);
            Assert.AreEqual(earlyCloseTime, equityHours.EarlyCloses[date]);
        }

        [Test]
        public void CorrectlyReadsUsEquity2028SpecialHours()
        {
            var exchangeHours = MarketHoursDatabase.FromDataFolder()
                .GetExchangeHours(Market.USA, null, SecurityType.Equity);

            var holidays = new[]
            {
                new DateTime(2028, 1, 17),
                new DateTime(2028, 2, 21),
                new DateTime(2028, 4, 14),
                new DateTime(2028, 5, 29),
                new DateTime(2028, 6, 19),
                new DateTime(2028, 7, 4),
                new DateTime(2028, 9, 4),
                new DateTime(2028, 11, 23),
                new DateTime(2028, 12, 25)
            };

            foreach (var holiday in holidays)
            {
                Assert.IsTrue(exchangeHours.Holidays.Contains(holiday));
            }
            Assert.IsFalse(exchangeHours.Holidays.Contains(new DateTime(2028, 1, 1)));

            var earlyCloseTime = new TimeSpan(13, 0, 0);
            Assert.AreEqual(earlyCloseTime, exchangeHours.EarlyCloses[new DateTime(2028, 7, 3)]);
            Assert.AreEqual(earlyCloseTime, exchangeHours.EarlyCloses[new DateTime(2028, 11, 24)]);
        }

        [TestCase("AUP", Market.COMEX, true)]
        [TestCase("AA6", Market.NYMEX, true)]
        [TestCase("6A", Market.CME, false)]
        [TestCase("30Y", Market.CBOT, false)]
        [TestCase("HE", Market.CME, true)]
        [TestCase("AW", Market.CBOT, true)]
        [TestCase("HE", Market.CME, true)]
        [TestCase("AW", Market.CBOT, true)]
        [TestCase("LE", Market.CME, true)]
        [TestCase("BCF", Market.CBOT, true)]
        [TestCase("GD", Market.CME, true)]
        [TestCase("BWF", Market.CBOT, true)]
        [TestCase("CSC", Market.CME, true)]
        [TestCase("GNF", Market.CME, true)]
        [TestCase("GDK", Market.CME, true)]
        public void CorrectlyReadsCMEGroupFutureHolidayGoodFridaySchedule(string futureTicker, string market, bool isHoliday)
        {
            var provider = MarketHoursDatabase.FromDataFolder();
            var ticker = OptionSymbol.MapToUnderlying(futureTicker, SecurityType.Future);
            var future = Symbol.Create(ticker, SecurityType.Future, market);

            var futureEntry = provider.GetEntry(market, ticker, future.SecurityType);
            var holidays = futureEntry.ExchangeHours.Holidays;
            var holidayDate = DateTime.Parse("4/7/2023", CultureInfo.InvariantCulture);
            Assert.AreEqual(isHoliday, holidays.Contains(holidayDate));
        }

        [TestCase("2YY", Market.CBOT, "4/7/2023", true)]
        [TestCase("TN", Market.CBOT, "4/7/2023", true)]
        [TestCase("6A", Market.CME, "4/7/2023", true)]
        [TestCase("6Z", Market.CME, "4/7/2023", true)]
        [TestCase("M6A", Market.CME, "4/7/2023", true)]
        [TestCase("MCD", Market.CME, "4/7/2023", true)]
        [TestCase("AW", Market.CBOT, "4/6/2023", false)]
        [TestCase("BCF", Market.CBOT, "4/6/2023", false)]
        [TestCase("BWF", Market.CBOT, "4/6/2023", false)]
        [TestCase("ZC", Market.CBOT, "4/6/2023", false)]
        [TestCase("DC", Market.CME, "4/7/2023", false)]
        [TestCase("DY", Market.CME, "4/7/2023", false)]
        [TestCase("GNF", Market.CME, "4/6/2023", true)]
        [TestCase("GDK", Market.CME, "4/6/2023", true)]
        public void CorrectlyReadsCMEGroupFutureEarlyCloses(string futureTicker, string market, string date, bool isEarlyClose)
        {
            var provider = MarketHoursDatabase.FromDataFolder();
            var ticker = OptionSymbol.MapToUnderlying(futureTicker, SecurityType.Future);
            var future = Symbol.Create(ticker, SecurityType.Future, market);

            var futureEntry = provider.GetEntry(market, ticker, future.SecurityType);
            var earlyCloses = futureEntry.ExchangeHours.EarlyCloses;
            var earlyCloseDate = DateTime.Parse(date, CultureInfo.InvariantCulture);
            Assert.AreEqual(isEarlyClose, earlyCloses.Keys.Contains(earlyCloseDate));
            if (isEarlyClose)
            {
                var holidays = futureEntry.ExchangeHours.Holidays;
                Assert.IsFalse(holidays.Contains(earlyCloseDate));
            }
        }

        /// <summary>
        /// An early close or a late open only says something about a day the exchange trades. Both get
        /// carried from one year to the next, and carrying them by calendar date rather than by trading
        /// day strands them on full holidays and on weekends as soon as a holiday shifts weekday.
        /// </summary>
        [Test]
        public void EarlyClosesAndLateOpensFallOnTradingDays()
        {
            var provider = MarketHoursDatabase.FromDataFolder();
            var failures = new List<string>();

            foreach (var (key, entry) in provider.ExchangeHoursListing)
            {
                var exchangeHours = entry.ExchangeHours;
                var dateSets = new[]
                {
                    ("early close", exchangeHours.EarlyCloses.Keys.AsEnumerable()),
                    ("late open", exchangeHours.LateOpens.Keys.AsEnumerable())
                };

                foreach (var (name, dates) in dateSets)
                {
                    foreach (var date in dates.Where(date => date.Year >= FirstAuditedCalendarYear))
                    {
                        if (exchangeHours.Holidays.Contains(date))
                        {
                            failures.Add($"{key}: {name} on {date:d} is also a holiday");
                        }
                        else if (exchangeHours.MarketHours.TryGetValue(date.DayOfWeek, out var localMarketHours)
                            && localMarketHours.IsClosedAllDay)
                        {
                            failures.Add($"{key}: {name} on {date:d} is a {date.DayOfWeek}, which never trades");
                        }
                    }
                }
            }

            Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
        }

        // On a US holiday the grains are closed during the day and reopen in the evening, and the metals and VX trade a
        // shortened session; the market-wide holiday must not close these roots for the whole day
        [TestCase("ZS", Market.CBOT, "2014-01-20")]
        [TestCase("ZS", Market.CBOT, "2016-02-15")]
        [TestCase("ZS", Market.CBOT, "2022-01-17")]
        [TestCase("ZS", Market.CBOT, "2024-05-27")]
        [TestCase("ZW", Market.CBOT, "2022-01-17")]
        [TestCase("GC", Market.COMEX, "2023-01-16")]
        [TestCase("GC", Market.COMEX, "2020-05-25")]
        [TestCase("HG", Market.COMEX, "2023-01-16")]
        [TestCase("HG", Market.COMEX, "2021-07-05")]
        [TestCase("PL", Market.NYMEX, "2023-01-16")]
        [TestCase("PL", Market.NYMEX, "2019-01-21")]
        [TestCase("VX", Market.CFE, "2023-01-16")]
        [TestCase("VX", Market.CFE, "2018-01-15")]
        [TestCase("MGC", Market.COMEX, "2023-01-16")]
        [TestCase("GC", Market.COMEX, "2007-01-15")]
        [TestCase("GC", Market.COMEX, "2008-01-21")]
        [TestCase("SI", Market.COMEX, "2008-01-21")]
        [TestCase("HG", Market.COMEX, "2008-01-21")]
        [TestCase("PL", Market.NYMEX, "2008-01-21")]
        [TestCase("PA", Market.NYMEX, "2008-01-21")]
        public void FuturesTradeOnUsHolidaySessions(string ticker, string market, string date)
        {
            var exchangeHours = GetFutureExchangeHours(ticker, market);
            var day = Parse.DateTimeExact(date, "yyyy-MM-dd");

            Assert.IsTrue(exchangeHours.IsDateOpen(day, true), $"{ticker} {date}");
        }

        // On the National Day of Mourning of 2025-01-09 CME Group kept the metals on their normal hours
        [TestCase("GC")]
        [TestCase("SI")]
        [TestCase("HG")]
        [TestCase("MGC")]
        [TestCase("SIL")]
        [TestCase("AUP")]
        public void ComexMetalsTradeTheirNormalSessionOnTheDayOfMourning(string ticker)
        {
            var exchangeHours = GetFutureExchangeHours(ticker, Market.COMEX);
            var day = new DateTime(2025, 1, 9);

            Assert.IsFalse(exchangeHours.Holidays.Contains(day));
            Assert.IsTrue(exchangeHours.IsOpen(day.AddHours(12), false), "12:00");
            Assert.IsTrue(exchangeHours.IsOpen(day.AddHours(16).AddMinutes(30), true), "16:30");
            Assert.IsFalse(exchangeHours.IsOpen(day.AddHours(17).AddMinutes(30), true), "17:30");
            Assert.IsTrue(exchangeHours.IsOpen(day.AddHours(18).AddMinutes(30), true), "18:30");
        }

        // From 2009 to 2023 the metals closed early on US holidays, at the close of MGC, and reopened at 18:00 New York time
        [TestCase("GC", Market.COMEX, "2023-01-16", 14, 30)]
        [TestCase("GC", Market.COMEX, "2020-05-25", 13, 0)]
        [TestCase("HG", Market.COMEX, "2021-07-05", 13, 0)]
        [TestCase("PL", Market.NYMEX, "2019-01-21", 13, 0)]
        public void MetalsCloseEarlyOnUsHolidaysFrom2009(string ticker, string market, string date, int closeHour, int closeMinute)
        {
            var exchangeHours = GetFutureExchangeHours(ticker, market);
            var day = Parse.DateTimeExact(date, "yyyy-MM-dd");
            var close = day.AddHours(closeHour).AddMinutes(closeMinute);

            Assert.IsTrue(exchangeHours.IsOpen(close.AddMinutes(-1), false), $"{ticker} {date} regular before the close");
            Assert.IsFalse(exchangeHours.IsOpen(close, false), $"{ticker} {date} regular at the close");
            Assert.IsFalse(exchangeHours.IsOpen(close, true), $"{ticker} {date} extended at the close");
            Assert.IsFalse(exchangeHours.IsOpen(day.AddHours(17).AddMinutes(30), true), $"{ticker} {date} 17:30");
            Assert.IsTrue(exchangeHours.IsOpen(day.AddHours(18).AddMinutes(30), true), $"{ticker} {date} 18:30");
        }

        // Before 2009 the metals traded on US holidays until the 17:15 break and reopened at 18:00 New York time
        [TestCase("GC", Market.COMEX, "2007-01-15")]
        [TestCase("GC", Market.COMEX, "2008-01-21")]
        [TestCase("HG", Market.COMEX, "2008-02-18")]
        [TestCase("PL", Market.NYMEX, "2008-09-01")]
        public void MetalsTradeOnUsHolidaysBefore2009(string ticker, string market, string date)
        {
            var exchangeHours = GetFutureExchangeHours(ticker, market);
            var day = Parse.DateTimeExact(date, "yyyy-MM-dd");

            Assert.IsTrue(exchangeHours.IsOpen(day.AddHours(12), false), $"{ticker} {date} 12:00");
            Assert.IsFalse(exchangeHours.IsOpen(day.AddHours(17).AddMinutes(30), true), $"{ticker} {date} 17:30");
            Assert.IsTrue(exchangeHours.IsOpen(day.AddHours(18).AddMinutes(30), true), $"{ticker} {date} 18:30");
            // expiration rules still skip the market-wide holiday
            Assert.IsTrue(exchangeHours.BankHolidays.Contains(day), $"{ticker} {date} bank holiday");
        }

        // The soybean complex traded the day session and the evening of 2024-01-02, without the overnight session after New Year's Day
        [TestCase("ZS")]
        [TestCase("ZL")]
        [TestCase("ZM")]
        public void SoybeansTradeTheDayAfterNewYearsDay2024(string ticker)
        {
            var exchangeHours = GetFutureExchangeHours(ticker, Market.CBOT);
            var day = new DateTime(2024, 1, 2);

            Assert.IsFalse(exchangeHours.Holidays.Contains(day));
            Assert.IsFalse(exchangeHours.IsOpen(day.AddHours(6), true), "06:00");
            Assert.IsTrue(exchangeHours.IsOpen(day.AddHours(9), false), "09:00");
            Assert.IsFalse(exchangeHours.IsOpen(day.AddHours(13).AddMinutes(30), true), "13:30");
            Assert.IsTrue(exchangeHours.IsOpen(day.AddHours(19).AddMinutes(30), true), "19:30");
        }

        // On these US holidays CFE trades VX in extended hours only: from the evening before until 10:30 Chicago time, and again
        // from 17:00 for the next trade date, except on a Friday. There are no regular trading hours that day
        [TestCase("2018-01-15", true)]
        [TestCase("2023-11-23", true)]
        [TestCase("2024-07-04", true)]
        [TestCase("2025-01-20", true)]
        [TestCase("2025-11-27", true)]
        [TestCase("2026-01-19", true)]
        [TestCase("2020-07-03", false)]
        [TestCase("2025-07-04", false)]
        public void VxTradesExtendedHoursOnlyOnUsHolidays(string date, bool reopensInTheEvening)
        {
            var exchangeHours = GetFutureExchangeHours("VX", Market.CFE);
            var day = Parse.DateTimeExact(date, "yyyy-MM-dd");

            Assert.IsFalse(exchangeHours.IsOpen(day.AddHours(9), false), "09:00 regular");
            Assert.IsTrue(exchangeHours.IsOpen(day.AddHours(9), true), "09:00 extended");
            Assert.IsTrue(exchangeHours.IsOpen(day.AddHours(10).AddMinutes(29), true), "10:29 extended");
            Assert.IsFalse(exchangeHours.IsOpen(day.AddHours(10).AddMinutes(30), true), "10:30 extended");
            Assert.IsFalse(exchangeHours.IsOpen(day.AddHours(17).AddMinutes(30), false), "17:30 regular");
            Assert.AreEqual(reopensInTheEvening, exchangeHours.IsOpen(day.AddHours(17).AddMinutes(30), true), "17:30 extended");
            // expiration rules still skip the market-wide holiday
            Assert.IsTrue(exchangeHours.BankHolidays.Contains(day));
        }

        // Before the overnight session started in June 2014, CFE traded VX on US holidays from 02:00 to 10:30 Chicago time only
        [TestCase("2014-01-20")]
        [TestCase("2014-02-17")]
        [TestCase("2014-05-26")]
        public void VxTradesFromTwoAmOnUsHolidaysBeforeTheOvernightSession(string date)
        {
            var exchangeHours = GetFutureExchangeHours("VX", Market.CFE);
            var day = Parse.DateTimeExact(date, "yyyy-MM-dd");

            Assert.IsFalse(exchangeHours.IsOpen(day.AddHours(1).AddMinutes(59), true), "01:59 extended");
            Assert.IsTrue(exchangeHours.IsOpen(day.AddHours(2), true), "02:00 extended");
            Assert.IsFalse(exchangeHours.IsOpen(day.AddHours(9), false), "09:00 regular");
            Assert.IsTrue(exchangeHours.IsOpen(day.AddHours(10).AddMinutes(29), true), "10:29 extended");
            Assert.IsFalse(exchangeHours.IsOpen(day.AddHours(10).AddMinutes(30), true), "10:30 extended");
            Assert.IsFalse(exchangeHours.IsOpen(day.AddHours(17).AddMinutes(30), true), "17:30 extended");
        }

        // On Christmas Day and New Year's Day VX only reopens in the evening
        [TestCase("2017-12-25", 18)]
        [TestCase("2023-12-25", 18)]
        [TestCase("2017-01-02", 17)]
        public void VxReopensInTheEveningOnChristmasAndNewYearsDay(string date, int reopenHour)
        {
            var exchangeHours = GetFutureExchangeHours("VX", Market.CFE);
            var day = Parse.DateTimeExact(date, "yyyy-MM-dd");

            Assert.IsFalse(exchangeHours.IsOpen(day.AddHours(10), true), "10:00");
            Assert.IsFalse(exchangeHours.IsOpen(day.AddHours(reopenHour).AddMinutes(-1), true), "before the reopening");
            Assert.IsTrue(exchangeHours.IsOpen(day.AddHours(reopenHour).AddMinutes(30), true), "after the reopening");
            Assert.IsFalse(exchangeHours.IsOpen(day.AddHours(reopenHour).AddMinutes(30), false), "regular hours");
        }

        private static SecurityExchangeHours GetFutureExchangeHours(string ticker, string market)
        {
            return MarketHoursDatabase.FromDataFolder()
                .GetExchangeHours(market, Symbol.Create(ticker, SecurityType.Future, market), SecurityType.Future);
        }

        // The grains close at 12:05 Chicago time the day after Thanksgiving and on Christmas Eve
        [TestCase("ZS", "2015-11-27")]
        [TestCase("ZS", "2018-11-23")]
        [TestCase("ZS", "2019-12-24")]
        [TestCase("ZS", "2021-11-26")]
        [TestCase("ZS", "2024-11-29")]
        [TestCase("ZW", "2024-11-29")]
        [TestCase("ZW", "2021-11-26")]
        public void GrainsCloseEarlyAfterThanksgivingAndOnChristmasEve(string ticker, string date)
        {
            var exchangeHours = GetFutureExchangeHours(ticker, Market.CBOT);
            var day = Parse.DateTimeExact(date, "yyyy-MM-dd");

            Assert.IsTrue(exchangeHours.EarlyCloses.TryGetValue(day, out var close), $"{ticker} {date} has no early close");
            Assert.AreEqual(new TimeSpan(12, 5, 0), close, $"{ticker} {date}");
        }

        [TestCase("BIO", Market.CME, true)]
        [TestCase("5YY", Market.CBOT, true)]
        [TestCase("6E", Market.CME, true)]
        [TestCase("BTC", Market.CME, true)]
        [TestCase("A8O", Market.NYMEX, true)]
        [TestCase("PAM", Market.NYMEX, true)]
        [TestCase("ZC", Market.CBOT, false)]
        [TestCase("LBR", Market.CME, false)]
        [TestCase("HE", Market.CME, false)]
        [TestCase("DY", Market.CME, false)]
        [TestCase("YO", Market.NYMEX, true)]
        public void CorrectlyReadsCMEGroupFutureBankHolidays(string futureTicker, string market, bool isBankHoliday)
        {
            var provider = MarketHoursDatabase.FromDataFolder();
            var future = Symbol.Create(futureTicker, SecurityType.Future, market);

            var futureEntry = provider.GetEntry(market, future, future.SecurityType);
            var bankHolidays = futureEntry.ExchangeHours.BankHolidays;
            var bankHoliday = new DateTime(2025, 11, 27);
            Assert.AreEqual(isBankHoliday, bankHolidays.Contains(bankHoliday));
            Assert.AreEqual(isBankHoliday, futureEntry.ExchangeHours.IsDateOpen(bankHoliday, extendedMarketHours: true));
        }

        [TestCase("2YY", Market.CBOT, true)]
        [TestCase("TN", Market.CBOT, true)]
        [TestCase("6A", Market.CME, true)]
        [TestCase("6Z", Market.CME, true)]
        [TestCase("M6A", Market.CME, true)]
        [TestCase("MCD", Market.CME, true)]
        [TestCase("AW", Market.CBOT, false)]
        [TestCase("BCF", Market.CBOT, false)]
        [TestCase("BWF", Market.CBOT, false)]
        [TestCase("ZC", Market.CBOT, false)]
        [TestCase("DC", Market.CME, false)]
        [TestCase("DY", Market.CME, false)]
        [TestCase("GNF", Market.CME, false)]
        [TestCase("GDK", Market.CME, false)]
        public void CheckJustEarlyClosesOrJustHolidaysForCMEGroupFuturesOnGoodFriday(string futureTicker, string market, bool isEarlyClose)
        {
            var provider = MarketHoursDatabase.FromDataFolder();
            var ticker = OptionSymbol.MapToUnderlying(futureTicker, SecurityType.Future);
            var future = Symbol.Create(ticker, SecurityType.Future, market);

            var futureEntry = provider.GetEntry(market, ticker, future.SecurityType);
            var earlyCloses = futureEntry.ExchangeHours.EarlyCloses;
            var holidays = futureEntry.ExchangeHours.Holidays;

            var goodFriday = DateTime.Parse("4/7/2023", CultureInfo.InvariantCulture);

            Assert.AreEqual(isEarlyClose, earlyCloses.Keys.Contains(goodFriday));
            Assert.AreEqual(!isEarlyClose, holidays.Contains(goodFriday));
        }

        [TestCase("ES", Market.CME)]
        [TestCase("30Y", Market.CBOT)]
        [TestCase("M6B", Market.CME)]
        [TestCase("BTC", Market.CME)]
        [TestCase("ABT", Market.NYMEX)]
        [TestCase("AUP", Market.COMEX)]
        public void EarlyClosesResumesAgainIfLateOpen(string futureTicker, string market)
        {
            var provider = MarketHoursDatabase.FromDataFolder();
            var ticker = OptionSymbol.MapToUnderlying(futureTicker, SecurityType.Future);
            var future = Symbol.Create(ticker, SecurityType.Future, market);

            var futureEntry = provider.GetEntry(market, ticker, future.SecurityType);
            var earlyCloseDate = DateTime.Parse("9/4/2023", CultureInfo.InvariantCulture);
            var earlyCloseHour = futureEntry.ExchangeHours.EarlyCloses[earlyCloseDate];
            var lateOpenHour = futureEntry.ExchangeHours.LateOpens[earlyCloseDate];

            Assert.AreEqual(earlyCloseHour, futureEntry.ExchangeHours.GetMarketHours(earlyCloseDate).GetMarketClose(new TimeSpan(0, 0, 0), true));
            Assert.AreEqual(lateOpenHour, futureEntry.ExchangeHours.GetMarketHours(earlyCloseDate).GetMarketOpen(earlyCloseHour, true));
        }

        [TestCase("6/25/2008", "14:30:00", "6/24/2008")]
        [TestCase("9/15/2009", "14:30:00", "9/14/2009")]
        [TestCase("7/24/2012", "13:00:00", "7/23/2012")]
        [TestCase("5/22/2013", "13:00:00", "5/21/2013")]
        [TestCase("9/23/2013", "13:00:00", "9/19/2013")]
        [TestCase("9/16/2014", "13:00:00", "9/15/2014")]
        [TestCase("8/19/2020", "13:30:00", "8/18/2020")]
        [TestCase("6/28/2021", "13:30:00", "6/25/2021")]
        [TestCase("8/25/2022", "13:00:00", "8/24/2022")]
        [TestCase("10/9/2023", "14:00:00", "10/6/2023")]
        public void HangSengIndexTradesOnlyInTheAfternoonOnSevereWeatherDays(string date, string afternoonOpen, string previousTradingDay)
        {
            var provider = MarketHoursDatabase.FromDataFolder();
            var index = Symbol.Create("HSI", SecurityType.Index, Market.HKFE);
            var exchangeHours = provider.GetExchangeHours(Market.HKFE, index, SecurityType.Index);
            var severeWeatherDay = DateTime.Parse(date, CultureInfo.InvariantCulture);

            var segment = exchangeHours.GetMarketHours(severeWeatherDay).Segments.Single();
            Assert.AreEqual(TimeSpan.Parse(afternoonOpen, CultureInfo.InvariantCulture), segment.Start);
            Assert.AreEqual(new TimeSpan(16, 0, 0), segment.End);
            Assert.AreEqual(MarketHoursState.Market, segment.State);

            var ordinaryDay = DateTime.Parse(previousTradingDay, CultureInfo.InvariantCulture);
            Assert.AreEqual(2, exchangeHours.GetMarketHours(ordinaryDay).Segments.Count);
        }

        // On the eves of Christmas, New Year and Lunar New Year HSI futures trade until 12:30, without an afternoon or after-hours session.
        // The previous evening's after-hours session ends at 03:00 of the eve, except on a Monday
        [TestCase("2018-12-24", "Monday: PreMarket: 08:45:00-09:15:00 | Market: 09:15:00-12:30:00")]
        [TestCase("2024-02-09", "Friday: PreMarket: 00:00:00-03:00:00 | PreMarket: 08:45:00-09:15:00 | Market: 09:15:00-12:30:00")]
        [TestCase("2025-12-24", "Wednesday: PreMarket: 00:00:00-03:00:00 | PreMarket: 08:45:00-09:15:00 | Market: 09:15:00-12:30:00")]
        [TestCase("2025-12-31", "Wednesday: PreMarket: 00:00:00-03:00:00 | PreMarket: 08:45:00-09:15:00 | Market: 09:15:00-12:30:00")]
        [TestCase("2026-02-16", "Monday: PreMarket: 08:45:00-09:15:00 | Market: 09:15:00-12:30:00")]
        [TestCase("2026-12-24", "Thursday: PreMarket: 00:00:00-03:00:00 | PreMarket: 08:45:00-09:15:00 | Market: 09:15:00-12:30:00")]
        [TestCase("2026-12-31", "Thursday: PreMarket: 00:00:00-03:00:00 | PreMarket: 08:45:00-09:15:00 | Market: 09:15:00-12:30:00")]
        public void HangSengFuturesTradeUntil1230OnEves(string date, string expectedHours)
        {
            var exchangeHours = MarketHoursDatabase.FromDataFolder().GetEntry(Market.HKFE, "HSI", SecurityType.Future).ExchangeHours;
            var eve = DateTime.Parse(date, CultureInfo.InvariantCulture);

            Assert.AreEqual(expectedHours, exchangeHours.GetMarketHours(eve).ToString());
            Assert.AreEqual(new TimeSpan(12, 30, 0), exchangeHours.EarlyCloses[eve]);
            Assert.IsTrue(exchangeHours.IsOpen(eve.Add(new TimeSpan(12, 29, 0)), false));
            Assert.IsFalse(exchangeHours.IsOpen(eve.Add(new TimeSpan(12, 30, 0)), true));
            // there's no after-hours session, which would end at 03:00 of the next date
            Assert.IsFalse(exchangeHours.IsOpen(eve.AddDays(1).AddHours(1), true));
        }

        // 2027-01-01 is a Friday holiday: there's no after-hours session to continue on the Saturday,
        // so the next opening after the 2026-12-31 eve is the Monday's pre-market
        [TestCase("2026-12-31 12:30")]
        [TestCase("2027-01-01 18:00")]
        public void HangSengFuturesNextOpenAfterTheNewYearEve(string time)
        {
            var exchangeHours = MarketHoursDatabase.FromDataFolder().GetEntry(Market.HKFE, "HSI", SecurityType.Future).ExchangeHours;
            var localTime = DateTime.Parse(time, CultureInfo.InvariantCulture);

            Assert.AreEqual(new DateTime(2027, 1, 4, 8, 45, 0), exchangeHours.GetNextMarketOpen(localTime, true));
        }

        // HSI futures' after-hours session starts at 17:00 from 2026-07-20, at 17:15 before, and ends at 03:00 of the next date
        [TestCase("2026-07-16", "17:15:00")]
        [TestCase("2026-07-17", "17:15:00")]
        [TestCase("2026-07-20", "17:00:00")]
        [TestCase("2026-12-04", "17:00:00")]
        public void HangSengFuturesAfterHoursSessionStart(string date, string afterHoursStart)
        {
            var exchangeHours = MarketHoursDatabase.FromDataFolder().GetEntry(Market.HKFE, "HSI", SecurityType.Future).ExchangeHours;
            var day = DateTime.Parse(date, CultureInfo.InvariantCulture);
            var start = day.Add(TimeSpan.Parse(afterHoursStart, CultureInfo.InvariantCulture));

            Assert.AreEqual($"PostMarket: {afterHoursStart}-1.00:00:00", exchangeHours.GetMarketHours(day).Segments.Last().ToString());
            Assert.IsFalse(exchangeHours.IsOpen(start.AddMinutes(-1), true));
            Assert.IsTrue(exchangeHours.IsOpen(start, true));
            Assert.IsTrue(exchangeHours.IsOpen(day.AddDays(1).Add(new TimeSpan(2, 59, 0)), true));
            Assert.IsFalse(exchangeHours.IsOpen(day.AddDays(1).AddHours(3), true));
        }

        // the 17:00 start is HSI's: the HKFE futures without an entry of their own keep the after-hours session starting at 17:15
        [TestCase("2026-07-16")]
        [TestCase("2026-12-04")]
        public void OtherHkfeFuturesKeepTheAfterHoursSessionStart(string date)
        {
            var exchangeHours = MarketHoursDatabase.FromDataFolder().GetEntry(Market.HKFE, "VHSI", SecurityType.Future).ExchangeHours;
            var day = DateTime.Parse(date, CultureInfo.InvariantCulture);

            Assert.AreEqual("PostMarket: 17:15:00-1.00:00:00", exchangeHours.GetMarketHours(day).Segments.Last().ToString());
            Assert.IsFalse(exchangeHours.IsOpen(day.Add(new TimeSpan(17, 5, 0)), true));
        }

        [Test]
        public void CorrectlyReadFxcmForexMarketHours()
        {
            string file = Path.Combine("TestData", "SampleMarketHoursDatabase.json");
            var exchangeHours = GetMarketHoursDatabase(file);

            var equityHours = exchangeHours.GetExchangeHours(Market.FXCM, null, SecurityType.Forex);
            foreach (var day in equityHours.MarketHours.Keys)
            {
                var marketHours = equityHours.MarketHours[day];
                if (day == DayOfWeek.Saturday)
                {
                    Assert.IsTrue(marketHours.IsClosedAllDay);
                }
                else if (day != DayOfWeek.Sunday && day != DayOfWeek.Friday)
                {
                    Assert.IsTrue(marketHours.IsOpenAllDay);
                }
                else if (day == DayOfWeek.Sunday)
                {
                    Assert.AreEqual(new TimeSpan(17, 0, 0), marketHours.GetMarketOpen(TimeSpan.Zero, true));
                    Assert.AreEqual(new TimeSpan(17, 0, 0), marketHours.GetMarketOpen(TimeSpan.Zero, false));
                    Assert.AreEqual(new TimeSpan(24, 0, 0), marketHours.GetMarketClose(TimeSpan.Zero, false));
                    Assert.AreEqual(new TimeSpan(24, 0, 0), marketHours.GetMarketClose(TimeSpan.Zero, true));
                }
                else
                {
                    Assert.AreEqual(new TimeSpan(0, 0, 0), marketHours.GetMarketOpen(TimeSpan.Zero, true));
                    Assert.AreEqual(new TimeSpan(0, 0, 0), marketHours.GetMarketOpen(TimeSpan.Zero, false));
                    Assert.AreEqual(new TimeSpan(17, 0, 0), marketHours.GetMarketClose(TimeSpan.Zero, false));
                    Assert.AreEqual(new TimeSpan(17, 0, 0), marketHours.GetMarketClose(TimeSpan.Zero, true));
                }
            }
        }

        [Test]
        public void ReadsUsEquityDataTimeZone()
        {
            string file = Path.Combine("TestData", "SampleMarketHoursDatabase.json");
            var marketHoursDatabase = GetMarketHoursDatabase(file);

            Assert.AreEqual(TimeZones.NewYork, marketHoursDatabase.GetDataTimeZone(Market.USA, null, SecurityType.Equity));
        }

        [Test]
        public void AllMarketsAreAlwaysOpenWhenForceExchangeAlwaysOpenIsTrue()
        {
            var originalConfigValue = Config.Get("force-exchange-always-open");
            // Force all exchanges to be treated as always open, regardless of their actual hours
            Config.Set("force-exchange-always-open", "true");

            string file = Path.Combine("TestData", "SampleMarketHoursDatabase.json");
            var marketHoursDatabase = GetMarketHoursDatabase(file);

            foreach (var entry in marketHoursDatabase.ExchangeHoursListing)
            {
                var key = entry.Key;
                var exchangeHours = marketHoursDatabase.GetExchangeHours(key.Market, key.Symbol, key.SecurityType);

                // Assert that the market is considered always open under this configuration
                Assert.IsTrue(exchangeHours.IsMarketAlwaysOpen);
            }

            // Restore original config value after test
            Config.Set("force-exchange-always-open", originalConfigValue);
        }

        [Test]
        public void ReadsFxcmForexDataTimeZone()
        {
            string file = Path.Combine("TestData", "SampleMarketHoursDatabase.json");
            var marketHoursDatabase = GetMarketHoursDatabase(file);

            Assert.AreEqual(TimeZones.EasternStandard, marketHoursDatabase.GetDataTimeZone(Market.FXCM, null, SecurityType.Forex));
        }

        [TestCase("SPX", SecurityType.Index, Market.USA)]
        [TestCase("SPXW", SecurityType.Index, Market.USA)]
        [TestCase("AAPL", SecurityType.Equity, Market.USA)]
        [TestCase("SPY", SecurityType.Equity, Market.USA)]

        [TestCase("GC", SecurityType.Future, Market.COMEX)]
        [TestCase("SI", SecurityType.Future, Market.COMEX)]
        [TestCase("HG", SecurityType.Future, Market.COMEX)]
        [TestCase("ES", SecurityType.Future, Market.CME)]
        [TestCase("NQ", SecurityType.Future, Market.CME)]
        [TestCase("CL", SecurityType.Future, Market.NYMEX)]
        [TestCase("NG", SecurityType.Future, Market.NYMEX)]
        [TestCase("ZB", SecurityType.Future, Market.CBOT)]
        [TestCase("ZC", SecurityType.Future, Market.CBOT)]
        [TestCase("ZS", SecurityType.Future, Market.CBOT)]
        [TestCase("ZT", SecurityType.Future, Market.CBOT)]
        [TestCase("ZW", SecurityType.Future, Market.CBOT)]
        public void MissingOptionsEntriesResolveToUnderlyingMarketHours(string optionTicker, SecurityType securityType, string market)
        {
            var provider = MarketHoursDatabase.FromDataFolder();
            var underlyingTicker = OptionSymbol.MapToUnderlying(optionTicker, securityType);
            var underlying = Symbol.Create(underlyingTicker, securityType, market);
            var option = Symbol.CreateOption(
                underlying,
                market,
                default,
                default,
                default,
                SecurityIdentifier.DefaultDate);

            var underlyingEntry = provider.GetEntry(market, underlying, underlying.SecurityType);
            var optionEntry = provider.GetEntry(market, option, option.SecurityType);

            if (securityType == SecurityType.Future)
            {
                Assert.AreEqual(underlyingEntry, optionEntry);
            }
            else
            {
                Assert.AreEqual(underlyingEntry.ExchangeHours.Holidays, optionEntry.ExchangeHours.Holidays);
                Assert.AreEqual(underlyingEntry.ExchangeHours.LateOpens, optionEntry.ExchangeHours.LateOpens);
                Assert.AreEqual(underlyingEntry.ExchangeHours.EarlyCloses, optionEntry.ExchangeHours.EarlyCloses);
            }
        }

        [TestCase("SPX")]
        [TestCase("NDX")]
        [TestCase("VIX")]
        public void USIndexOptionsResolveToUnderlyingEarlyCloses(string optionTicker)
        {
            var provider = MarketHoursDatabase.FromDataFolder();
            var underlyingTicker = OptionSymbol.MapToUnderlying(optionTicker, SecurityType.Index);
            var underlying = Symbol.Create(underlyingTicker, SecurityType.Index, Market.USA);
            var option = Symbol.CreateOption(
                underlying,
                Market.USA,
                default,
                default,
                default,
                SecurityIdentifier.DefaultDate);

            var underlyingEntry = provider.GetEntry(Market.USA, underlying, underlying.SecurityType);
            var optionEntry = provider.GetEntry(Market.USA, option, option.SecurityType);
            Assert.AreEqual(underlyingEntry.ExchangeHours.EarlyCloses, optionEntry.ExchangeHours.EarlyCloses);
        }

        [TestCase("NDX", SecurityType.Index, "America/New_York", 13)]
        [TestCase("NDX", SecurityType.IndexOption, "America/New_York", 13)]
        [TestCase("NDXP", SecurityType.IndexOption, "America/New_York", 13)]
        [TestCase("NQX", SecurityType.IndexOption, "America/New_York", 13)]
        [TestCase("SPX", SecurityType.Index, "America/Chicago", 12)]
        [TestCase("SPX", SecurityType.IndexOption, "America/Chicago", 12)]
        [TestCase("SPXW", SecurityType.IndexOption, "America/Chicago", 12)]
        public void USIndexInheritedEarlyClosesKeepTheirInstant(string ticker, SecurityType securityType, string timeZone, int earlyCloseHour)
        {
            var date = new DateTime(2025, 11, 28);
            var symbol = Symbol.Create(OptionSymbol.MapToUnderlying(ticker, securityType), SecurityType.Index, Market.USA);
            if (securityType == SecurityType.IndexOption)
            {
                symbol = Symbol.CreateOption(symbol, ticker, Market.USA, OptionStyle.European, OptionRight.Call, 200m, date);
            }

            var exchangeHours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.USA, symbol, securityType);

            Assert.AreEqual(timeZone, exchangeHours.TimeZone.Id);
            Assert.AreEqual(new TimeSpan(earlyCloseHour, 0, 0), exchangeHours.EarlyCloses[date]);
            Assert.AreEqual(date.AddHours(earlyCloseHour), exchangeHours.GetLastDailyMarketClose(date, false));
        }

        [Test]
        public void InheritedEarlyClosesAndLateOpensAreConvertedToTheExchangeTimeZone()
        {
            var json = @"{
  ""entries"": {
    ""Index-usa-[*]"": {
      ""dataTimeZone"": ""America/Chicago"", ""exchangeTimeZone"": ""America/Chicago"",
      ""monday"": [], ""tuesday"": [], ""wednesday"": [], ""thursday"": [], ""friday"": [], ""saturday"": [], ""sunday"": [],
      ""holidays"": [],
      ""earlyCloses"": { ""11/28/2025"": ""12:00:00"", ""12/24/2025"": ""23:30:00"" },
      ""lateOpens"": { ""11/28/2025"": ""09:30:00"" }
    },
    ""Index-usa-NDX"": {
      ""dataTimeZone"": ""America/New_York"", ""exchangeTimeZone"": ""America/New_York"",
      ""monday"": [], ""tuesday"": [], ""wednesday"": [], ""thursday"": [], ""friday"": [], ""saturday"": [], ""sunday"": [],
      ""holidays"": []
    },
    ""Index-usa-TESTCHI"": {
      ""dataTimeZone"": ""America/Chicago"", ""exchangeTimeZone"": ""America/Chicago"",
      ""monday"": [], ""tuesday"": [], ""wednesday"": [], ""thursday"": [], ""friday"": [], ""saturday"": [], ""sunday"": [],
      ""holidays"": []
    },
    ""IndexOption-usa-NDXP"": {
      ""dataTimeZone"": ""America/Los_Angeles"", ""exchangeTimeZone"": ""America/Los_Angeles"",
      ""monday"": [], ""tuesday"": [], ""wednesday"": [], ""thursday"": [], ""friday"": [], ""saturday"": [], ""sunday"": [],
      ""holidays"": []
    }
  }
}";
            var database = JsonConvert.DeserializeObject<MarketHoursDatabase>(json);

            var newYork = database.GetExchangeHours(Market.USA, Symbol.Create("NDX", SecurityType.Index, Market.USA), SecurityType.Index);
            Assert.AreEqual(new TimeSpan(13, 0, 0), newYork.EarlyCloses[new DateTime(2025, 11, 28)]);
            Assert.AreEqual(new TimeSpan(10, 30, 0), newYork.LateOpens[new DateTime(2025, 11, 28)]);
            // 23:30 Chicago is 00:30 of the next day in New York
            Assert.IsFalse(newYork.EarlyCloses.ContainsKey(new DateTime(2025, 12, 24)));
            Assert.AreEqual(new TimeSpan(0, 30, 0), newYork.EarlyCloses[new DateTime(2025, 12, 25)]);

            var chicago = database.GetExchangeHours(Market.USA, Symbol.Create("TESTCHI", SecurityType.Index, Market.USA), SecurityType.Index);
            Assert.AreEqual(new TimeSpan(12, 0, 0), chicago.EarlyCloses[new DateTime(2025, 11, 28)]);
            Assert.AreEqual(new TimeSpan(9, 30, 0), chicago.LateOpens[new DateTime(2025, 11, 28)]);

            // the option inherits its New York underlying's calendar, already converted from the Chicago one
            var underlying = Symbol.Create("NDX", SecurityType.Index, Market.USA);
            var option = Symbol.CreateOption(underlying, "NDXP", Market.USA, OptionStyle.European, OptionRight.Call, 200m, new DateTime(2025, 11, 28));
            var losAngeles = database.GetExchangeHours(Market.USA, option, SecurityType.IndexOption);
            Assert.AreEqual(new TimeSpan(10, 0, 0), losAngeles.EarlyCloses[new DateTime(2025, 11, 28)]);
            Assert.AreEqual(new TimeSpan(7, 30, 0), losAngeles.LateOpens[new DateTime(2025, 11, 28)]);
            Assert.AreEqual(new TimeSpan(21, 30, 0), losAngeles.EarlyCloses[new DateTime(2025, 12, 24)]);
        }

        [TestCase("GC", Market.COMEX, "OG")]
        [TestCase("SI", Market.COMEX, "SO")]
        [TestCase("HG", Market.COMEX, "HXE")]
        [TestCase("ES", Market.CME, "ES")]
        [TestCase("NQ", Market.CME, "NQ")]
        [TestCase("CL", Market.NYMEX, "LO")]
        [TestCase("NG", Market.NYMEX, "ON")]
        [TestCase("ZB", Market.CBOT, "OZB")]
        [TestCase("ZC", Market.CBOT, "OZC")]
        [TestCase("ZS", Market.CBOT, "OZS")]
        [TestCase("ZT", Market.CBOT, "OZT")]
        [TestCase("ZW", Market.CBOT, "OZW")]
        public void FuturesOptionsGetDatabaseSymbolKey(string ticker, string market, string expected)
        {
            var future = Symbol.Create(ticker, SecurityType.Future, market);
            var option = Symbol.CreateOption(
                future,
                market,
                default(OptionStyle),
                default(OptionRight),
                default(decimal),
                SecurityIdentifier.DefaultDate);

            Assert.AreEqual(expected, MarketHoursDatabase.GetDatabaseSymbolKey(option));
        }

        [Test]
        public void CustomEntriesStoredAndFetched()
        {
            var database = MarketHoursDatabase.FromDataFolder();
            var ticker = "BTC";
            var hours = SecurityExchangeHours.AlwaysOpen(TimeZones.Berlin);
            var entry = database.SetEntry(Market.USA, ticker, SecurityType.Base, hours);

            // Assert our hours match the result
            Assert.AreEqual(hours, entry.ExchangeHours);

            // Fetch the entry to ensure we can access it with the ticker
            var fetchedEntry = database.GetEntry(Market.USA, ticker, SecurityType.Base);
            Assert.AreSame(entry, fetchedEntry);
        }

        [TestCase("UWU", SecurityType.Base)]
        [TestCase("SPX", SecurityType.Index)]
        public void CustomEntriesAreNotLostWhenReset(string ticker, SecurityType securityType)
        {
            var database = MarketHoursDatabase.FromDataFolder();
            var hours = SecurityExchangeHours.AlwaysOpen(TimeZones.Chicago);
            var entry = database.SetEntry(Market.USA, ticker, securityType, hours);

            MarketHoursDatabase.Entry returnedEntry;
            Assert.IsTrue(database.TryGetEntry(Market.USA, ticker, securityType, out returnedEntry));
            Assert.AreEqual(returnedEntry, entry);
            Assert.DoesNotThrow(() => database.UpdateDataFolderDatabase());
            Assert.IsTrue(database.TryGetEntry(Market.USA, ticker, securityType, out returnedEntry));
            Assert.AreEqual(returnedEntry, entry);
        }

        [TestCase("VIX9D")]
        [TestCase("VIX6M")]
        [TestCase("VIX1D")]
        [TestCase("VIX1Y")]
        [TestCase("VVIX")]
        [TestCase("RVX")]
        [TestCase("VXN")]
        [TestCase("VXD")]
        [TestCase("VWA")]
        [TestCase("VWB")]
        [TestCase("VXTH")]
        [TestCase("COR1M")]
        [TestCase("COR3M")]
        [TestCase("COR6M")]
        [TestCase("COR9M")]
        [TestCase("COR1Y")]
        [TestCase("COR30D")]
        [TestCase("BXD")]
        [TestCase("BXM")]
        [TestCase("BXN")]
        [TestCase("CLL")]
        [TestCase("VIX3M")]
        [TestCase("VIF")]
        [TestCase("VIN")]
        public void CorrectlyReadsCboeIndexMarketClose(string ticker)
        {
            var db = MarketHoursDatabase.FromDataFolder();
            var exchangeHours = db.GetExchangeHours(Market.USA, Symbol.Create(ticker, SecurityType.Index, Market.USA), SecurityType.Index);

            // Cboe's regular session for these indices ends at 16:15 ET, like VIX and SPX
            var date = new DateTime(2026, 9, 17);
            Assert.AreEqual(date.AddHours(8.5), exchangeHours.GetNextMarketOpen(date, false));
            Assert.AreEqual(date.Add(new TimeSpan(15, 15, 0)), exchangeHours.GetNextMarketClose(date, false));

            // and on early close days at 13:15 ET, 15 minutes after the equity markets
            var earlyClose = new DateTime(2025, 11, 28);
            Assert.AreEqual(earlyClose.Add(new TimeSpan(12, 15, 0)), exchangeHours.GetNextMarketClose(earlyClose, false));
        }

        [TestCase("CXU")]
        [TestCase("SKEW")]
        [TestCase("SPRI")]
        [TestCase("VPN")]
        public void DailyValueIndexSessionCoversItsPublication(string ticker)
        {
            var entry = MarketHoursDatabase.FromDataFolder()
                .GetEntry(Market.USA, Symbol.Create(ticker, SecurityType.Index, Market.USA), SecurityType.Index);
            Assert.AreEqual(TimeZones.NewYork, entry.DataTimeZone);

            // their only value of the day is published after the equity close, as late as 19:59 ET, on early close days too
            foreach (var date in new[] { new DateTime(2026, 9, 17), new DateTime(2025, 11, 28) })
            {
                Assert.AreEqual(date.AddHours(8.5), entry.ExchangeHours.GetNextMarketOpen(date, false));
                Assert.AreEqual(date.AddHours(19), entry.ExchangeHours.GetNextMarketClose(date, false));
            }
            Assert.IsFalse(entry.ExchangeHours.IsDateOpen(new DateTime(2025, 11, 27)));
        }

        [TestCase("VIX3M")]
        [TestCase("VVIX")]
        [TestCase("TESTIDX")]
        public void CorrectlyReadsCBOEIndexMarketHours(string ticker)
        {
            var db = MarketHoursDatabase.FromDataFolder();
            var symbol = Symbol.Create(ticker, SecurityType.Index, Market.CBOE);

            Assert.IsTrue(db.TryGetEntry(Market.CBOE, symbol, SecurityType.Index, out var entry));
            Assert.AreEqual(TimeZones.Chicago, entry.ExchangeHours.TimeZone);
            Assert.AreEqual(TimeZones.NewYork, entry.DataTimeZone);

            var weekdays = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
            foreach (var day in weekdays)
            {
                var marketSegment = entry.ExchangeHours.MarketHours[day].Segments.First(s => s.State == MarketHoursState.Market);
                Assert.AreEqual(new TimeSpan(8, 30, 0), marketSegment.Start);
                Assert.AreEqual(new TimeSpan(15, 15, 0), marketSegment.End);
            }
        }

        [Test]
        public void VerifyMarketHoursDataIntegrityForAllSymbols()
        {
            // Load the market hours database
            var marketHoursDatabase = MarketHoursDatabase.FromDataFolder();

            // Test all specific entries in parallel
            Parallel.ForEach(marketHoursDatabase.ExchangeHoursListing, entry =>
            {
                var securityType = entry.Key.SecurityType;
                var ticker = entry.Key.Symbol;
                Assert.IsFalse(string.IsNullOrEmpty(ticker), $"Ticker is null or empty");
                var market = entry.Key.Market;

                // Create symbol
                Symbol symbol;
                if (ticker.Contains("[*]") || ticker == "*")
                {
                    symbol = Symbol.Create("TEST_SYMBOL", securityType, market);
                }
                else
                {
                    symbol = Symbol.Create(ticker, securityType, market);
                }

                TestMarketHoursForSymbol(marketHoursDatabase, market, symbol, securityType);
            });
        }

        private static void TestMarketHoursForSymbol(MarketHoursDatabase marketHoursDatabase, string market, Symbol symbol, SecurityType securityType)
        {
            // Define date range (1998-01-01 to today, checking daily)
            var startDate = new DateTime(1998, 1, 1);
            var endDate = DateTime.Now;

            var exchangeHours = marketHoursDatabase.GetExchangeHours(market, symbol, securityType);

            // Check every day
            for (var date = startDate; date <= endDate; date = date.AddDays(1))
            {
                // Get market hours for this date
                var marketHours = exchangeHours.GetMarketHours(date);

                // Ensure market hours exist for the date
                Assert.IsNotNull(exchangeHours, "Exchange hours should not be null.");

                var segments = marketHours.Segments;
                for (int i = 1; i < segments.Count; i++)
                {
                    // Ensure segments do not overlap
                    Assert.LessOrEqual(segments[i - 1].End, segments[i].Start,
                        $"Segments overlap for {symbol} on {date:yyyy-MM-dd} between {segments[i - 1]} and {segments[i]}");
                }

                bool hasEarlyClose = exchangeHours.EarlyCloses.TryGetValue(date, out _);
                bool hasLateOpen = exchangeHours.LateOpens.TryGetValue(date, out var lateOpenTime);
                if (hasEarlyClose && hasLateOpen && segments.Count > 0)
                {
                    // Ensure LateOpen time is not after market close, but only when there is an EarlyClose
                    Assert.LessOrEqual(lateOpenTime, segments[^1].End,
                        $"Late open time {lateOpenTime} is after market close {segments[^1].End} for {symbol} on {date:yyyy-MM-dd}");
                }

                if (exchangeHours.Holidays.Contains(date))
                {
                    // Ensure market is fully closed on holidays
                    Assert.IsTrue(marketHours.IsClosedAllDay,
                        $"Market should be fully closed on holiday {date:yyyy-MM-dd} for {symbol}");
                }
            }
        }

        [TestCase("2026-08-25T00:30:00Z", true)]
        [TestCase("2026-08-25T20:58:00Z", true)]
        [TestCase("2026-08-25T20:59:00Z", false)]
        [TestCase("2026-08-25T22:04:00Z", false)]
        [TestCase("2026-08-25T22:05:00Z", true)]
        [TestCase("2026-12-16T00:30:00Z", true)]
        [TestCase("2026-12-16T21:58:00Z", true)]
        [TestCase("2026-12-16T21:59:00Z", false)]
        [TestCase("2026-12-16T23:04:00Z", false)]
        [TestCase("2026-12-16T23:05:00Z", true)]
        // Good Friday 2017: closed from the end of the Thursday session to the Sunday evening
        [TestCase("2017-04-13T20:58:00Z", true)]
        [TestCase("2017-04-14T00:30:00Z", false, "XAGCAD")]
        [TestCase("2017-04-14T12:00:00Z", false, "XAGCAD")]
        [TestCase("2017-04-16T22:05:00Z", true)]
        public void OandaGoldAndSilverCrossesFollowNewYorkTime(string utcTime, bool isOpen, string tickerWithoutTheHoliday = null)
        {
            var time = Parse.DateTimeExact(utcTime, "yyyy-MM-ddTHH:mm:ssZ", DateTimeStyles.AdjustToUniversal);
            var tickers = new[] { "AUD", "CAD", "CHF", "EUR", "GBP", "HKD", "JPY", "NZD", "SGD" }
                .SelectMany(currency => new[] { $"XAU{currency}", $"XAG{currency}" }).Append("XAUXAG");

            foreach (var fileName in new[] { MarketHoursDatabase.FileName, MarketHoursDatabase.FileNameV1 })
            {
                var database = GetMarketHoursDatabase(Path.Combine(Globals.GetDataFolderPath("market-hours"), fileName));
                foreach (var ticker in tickers.Where(x => x != tickerWithoutTheHoliday))
                {
                    var symbol = Symbol.Create(ticker, SecurityType.Cfd, Market.Oanda);
                    var entry = database.GetEntry(Market.Oanda, symbol, SecurityType.Cfd);

                    Assert.AreEqual(TimeZones.NewYork, entry.ExchangeHours.TimeZone, $"{fileName} {ticker}");
                    Assert.AreEqual(TimeZones.Utc, entry.DataTimeZone, $"{fileName} {ticker}");
                    Assert.AreEqual(isOpen, entry.ExchangeHours.IsOpen(time.ConvertFromUtc(TimeZones.NewYork), false), $"{fileName} {ticker}");
                }
            }
        }

        [TestCase("2027-03-25T20:58:00Z", true)]
        [TestCase("2027-03-26T00:30:00Z", false)]
        [TestCase("2027-12-23T21:58:00Z", true)]
        [TestCase("2027-12-24T00:30:00Z", false)]
        public void OandaGoldAndSilverCrossesCloseTheEveningBeforeAHoliday(string utcTime, bool isOpen)
        {
            var time = Parse.DateTimeExact(utcTime, "yyyy-MM-ddTHH:mm:ssZ", DateTimeStyles.AdjustToUniversal);
            var database = MarketHoursDatabase.FromDataFolder();
            foreach (var ticker in new[] { "XAUEUR", "XAGJPY", "XAUXAG", "XAUNZD", "XAGNZD" })
            {
                var hours = database.GetExchangeHours(Market.Oanda, Symbol.Create(ticker, SecurityType.Cfd, Market.Oanda), SecurityType.Cfd);
                Assert.AreEqual(isOpen, hours.IsOpen(time.ConvertFromUtc(TimeZones.NewYork), false), ticker);
            }
        }

        private static MarketHoursDatabase GetMarketHoursDatabase(string file)
        {
            return MarketHoursDatabase.FromFile(file);
        }
    }
}
