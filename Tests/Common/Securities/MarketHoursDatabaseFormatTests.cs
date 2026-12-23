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
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using QuantConnect.Logging;
using QuantConnect.Securities;
using QuantConnect.Util;

namespace QuantConnect.Tests.Common.Securities
{
    [TestFixture]
    public class MarketHoursDatabaseFormatTests
    {
        // the first trade date of US equities trading 23 hours a day, 5 days a week. Its session starts the evening before
        private static readonly DateTime UsEquity23x5StartDate = new DateTime(2026, 12, 7);

        private static readonly SecurityDatabaseKey UsEquityKey = new SecurityDatabaseKey(Market.USA, null, SecurityType.Equity);

        // the first trade date of HSI futures with the after-hours session starting at 17:00 instead of 17:15
        private static readonly DateTime HsiFutures1700AfterHoursStartDate = new DateTime(2026, 7, 20);

        // when HKFE futures close on the eves of Christmas, New Year and Lunar New Year
        private static readonly TimeSpan HkfeFuturesEveClose = new TimeSpan(12, 30, 0);

        // version 1 is not updated any more: the dates market-hours.json gets from here on are all later than this
        private static readonly DateTime Version1LastUpdate = new DateTime(2026, 12, 5);

        // VX futures trade extended hours only on the US holidays of CFE, which version 1 can't hold, so version 2 alone has them
        private static readonly SecurityDatabaseKey VxKey = new SecurityDatabaseKey(Market.CFE, "VX", SecurityType.Future);

        // the only entry of version 1 that comes before the generic entry of its market, see GetVersion1Hours
        private static readonly SecurityDatabaseKey DaxIndexKey = new SecurityDatabaseKey(Market.EUREX, "DAX", SecurityType.Index);

        private const string SampleDatabase = @"{ ""2"": {
  ""calendars"": {
    ""exchange"": {
      ""days"": { ""closed"": [""2025-01-01"", ""2025-07-04""], ""half"": [""2025-07-03""] }
    },
    ""product"": {
      ""overrideLevel"": 1,
      ""timeZone"": ""America/Chicago"",
      ""days"": {
        ""regular"": [""2025-01-01""]
      },
      ""hours"": [
        { ""open"": ""-05:00:00"", ""dates"": [""2025-03-03""] },
        { ""session"": [ { ""start"": ""08:00:00"", ""end"": ""10:00:00"", ""state"": ""market"" } ], ""dates"": [""2025-03-04""] },
        { ""close"": ""12:00:00"", ""dates"": [""2025-07-04""] }
      ]
    },
    ""banks"": {
      ""days"": {
        ""closed"": [""2025-10-13""]
      }
    }
  },
  ""schedules"": {
    ""future"": [
      {
        ""monday-friday"": [
          { ""start"": ""-06:00:00"", ""end"": ""09:30:00"", ""state"": ""premarket"" },
          { ""start"": ""09:30:00"", ""end"": ""17:00:00"", ""state"": ""market"" }
        ],
        ""half"": [
          { ""start"": ""-06:00:00"", ""end"": ""09:30:00"", ""state"": ""premarket"" },
          { ""start"": ""09:30:00"", ""end"": ""13:00:00"", ""state"": ""market"" }
        ]
      }
    ],
    ""equity"": [
      {
        ""monday-friday"": [ { ""start"": ""09:30:00"", ""end"": ""16:00:00"", ""state"": ""market"" } ]
      },
      {
        ""from"": ""2025-06-02"",
        ""monday-thursday"": [ { ""start"": ""09:00:00"", ""end"": ""17:00:00"", ""state"": ""market"" } ]
      }
    ]
  },
  ""entries"": {
    ""future"": [
      {
        ""market"": ""cme"",
        ""tickers"": [""aaa""],
        ""dataTimeZone"": ""UTC"",
        ""exchangeTimeZone"": ""America/New_York"",
        ""calendars"": [""exchange"", ""product""],
        ""bankHolidays"": [""banks""],
        ""schedule"": ""future""
      }
    ],
    ""equity"": [
      {
        ""market"": ""usa"",
        ""tickers"": [""bbb""],
        ""dataTimeZone"": ""America/New_York"",
        ""exchangeTimeZone"": ""America/New_York"",
        ""schedule"": ""equity""
      }
    ]
  }
} }";

        // the entry of the equity of the sample, to add what comes before it
        private const string EquityEntry = @"      {
        ""market"": ""usa"",
        ""tickers"": [""bbb""],";

        // where the session of the 'half' kind of day starts in the 'future' schedule. The 'exchange' calendar holds the dates of the kind too
        private const string HalfSession = @"        ""half"": [";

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
        public void DataFolderDatabaseIsNotVersion1()
        {
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.USA, Symbols.SPY, SecurityType.Equity);

            // version 1 can't hold more than one schedule
            Assert.AreEqual(2, hours.Schedules.Count);
            Assert.AreEqual(UsEquity23x5StartDate, hours.Schedules[1].StartDate);
        }

        /// <summary>
        /// Version 2 was created from version 1 mechanically, so both have to yield the same hours for every entry and date.
        /// The only entry written by hand is US equities, which differs from the start of its new schedule on. HKFE futures were
        /// corrected in version 2, and only where <see cref="GetVersion1HoursWithCorrections"/> says. The dates version 2
        /// got later, which version 1 has nothing for, are another difference. The DAX index has the holidays of the Eurex
        /// indexes, which version 1 loses. And the VX holiday sessions are in version 2 only, see <see cref="IsVersion2OnlySession"/>.
        /// </summary>
        [Test]
        public void HoursMatchVersion1()
        {
            var directory = Globals.GetDataFolderPath("market-hours");
            var version1 = MarketHoursDatabase.FromFile(Path.Combine(directory, MarketHoursDatabase.FileNameV1)).ExchangeHoursListing.ToDictionary();
            var current = MarketHoursDatabase.FromFile(Path.Combine(directory, MarketHoursDatabase.FileName)).ExchangeHoursListing.ToDictionary();

            CollectionAssert.AreEquivalent(version1.Keys.Select(key => key.ToString()), current.Keys.Select(key => key.ToString()));

            var start = new DateTime(1997, 12, 1);
            var end = new DateTime(2031, 2, 1);
            var differences = new List<string>();
            foreach (var kvp in version1)
            {
                var expected = GetVersion1Hours(version1, kvp.Key);
                var actual = current[kvp.Key];
                Assert.AreEqual(kvp.Value.DataTimeZone, actual.DataTimeZone, kvp.Key.ToString());
                Assert.AreEqual(expected.TimeZone, actual.ExchangeHours.TimeZone, kvp.Key.ToString());

                // the evening before the first trade date of the new schedule is already part of it
                var lastDate = kvp.Key.Equals(UsEquityKey) ? UsEquity23x5StartDate.AddDays(-2) : end;
                for (var date = start; date <= lastDate; date = date.AddDays(1))
                {
                    var expectedHours = ToString(GetVersion1HoursWithCorrections(kvp.Key, expected, date));
                    var actualHours = ToString(actual.ExchangeHours.GetMarketHours(date));
                    if (IsVersion2OnlySession(kvp.Key, expected, actual.ExchangeHours, date))
                    {
                        continue;
                    }
                    if (expectedHours != actualHours && !IsAddedLater(expected, date) && differences.Count < 20)
                    {
                        differences.Add($"{kvp.Key} {date:yyyy-MM-dd} version 1 [{expectedHours}] version 2 [{actualHours}]");
                    }

                    // when each day of the week is its own session, the trading days are the dates that are open
                    var closedByCorrection = IsHkfeFuturesSaturdayAfterEve(kvp.Key, expected, date);
                    if ((expected.IsDateOpen(date) != actual.ExchangeHours.IsTradingDay(date)
                        || (expected.IsDateOpen(date, true) && !closedByCorrection) != actual.ExchangeHours.IsTradingDay(date, true))
                        && !IsAddedLater(expected, date) && differences.Count < 20)
                    {
                        differences.Add($"{kvp.Key} {date:yyyy-MM-dd} trading day differs");
                    }
                }
            }

            Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
        }

        /// <summary>
        /// Holidays and bank holidays drive expiry rules, and algorithms read early closes and late opens, so they have to match too.
        /// Version 2 holds one thing per date, so it doesn't keep the early closes and late opens of version 1 that did nothing:
        /// the ones on a holiday or on a day of the week without hours. The dates version 2 got later are not in version 1. HKFE
        /// futures were corrected in version 2: their eves close at 12:30, and the Saturday after a Friday eve is a holiday.
        /// </summary>
        [Test]
        public void CalendarDatesMatchVersion1()
        {
            var directory = Globals.GetDataFolderPath("market-hours");
            var version1 = MarketHoursDatabase.FromFile(Path.Combine(directory, MarketHoursDatabase.FileNameV1)).ExchangeHoursListing.ToDictionary();
            var current = MarketHoursDatabase.FromFile(Path.Combine(directory, MarketHoursDatabase.FileName)).ExchangeHoursListing.ToDictionary();

            foreach (var kvp in version1)
            {
                var expected = GetVersion1Hours(version1, kvp.Key);
                var actual = current[kvp.Key].ExchangeHours;
                var holidays = expected.Holidays;
                var expectedHolidays = holidays.Concat(expected.EarlyCloses.Keys.Select(x => x.AddDays(1))
                    .Where(x => IsHkfeFuturesSaturdayAfterEve(kvp.Key, expected, x)));
                var expectedEarlyCloses = expected.EarlyCloses.Select(x => IsHkfeFutures(kvp.Key)
                    ? new KeyValuePair<DateTime, TimeSpan>(x.Key, HkfeFuturesEveClose) : x);

                bool IsInVersion1(DateTime date) => !IsAddedLater(expected, date);
                // a VX holiday session is a holiday in version 1 and a bank holiday in version 2, as for the other entries that trade on them
                bool IsVersion2Only(DateTime date) => IsVersion2OnlySession(kvp.Key, expected, actual, date);
                CollectionAssert.AreEquivalent(expectedHolidays.Where(x => !IsVersion2Only(x)), actual.Holidays.Where(IsInVersion1), $"{kvp.Key} holidays");
                CollectionAssert.AreEquivalent(expected.BankHolidays, actual.BankHolidays.Where(x => !IsVersion2Only(x)), $"{kvp.Key} bank holidays");

                bool HasEffect(DateTime date) => !holidays.Contains(date) && !expected.MarketHours[date.DayOfWeek].IsClosedAllDay;
                CollectionAssert.AreEquivalent(expectedEarlyCloses.Where(x => HasEffect(x.Key)),
                    actual.EarlyCloses.Where(x => HasEffect(x.Key) && IsInVersion1(x.Key)), $"{kvp.Key} early closes");
                CollectionAssert.AreEquivalent(expected.LateOpens.Where(x => HasEffect(x.Key)),
                    actual.LateOpens.Where(x => HasEffect(x.Key) && IsInVersion1(x.Key)), $"{kvp.Key} late opens");
            }
        }

        /// <summary>
        /// Gets the hours version 1 has for an entry, with the holidays the DAX index is meant to have. An entry of version 1 gets
        /// the holidays of the generic entry of its market, but not when it comes before it in the file, which only happens to the
        /// DAX index, see https://github.com/QuantConnect/Lean/issues/10209. The version 1 reader is left as it is, and in version 2
        /// the DAX index has the holidays of the Eurex indexes
        /// </summary>
        private static SecurityExchangeHours GetVersion1Hours(Dictionary<SecurityDatabaseKey, MarketHoursDatabase.Entry> version1, SecurityDatabaseKey key)
        {
            var hours = version1[key].ExchangeHours;
            if (!key.Equals(DaxIndexKey))
            {
                return hours;
            }

            var generic = version1[key.CreateCommonKey()].ExchangeHours;
            Assert.IsEmpty(hours.Holidays);
            Assert.IsNotEmpty(generic.Holidays);
            // the generic entry has no bank holidays, early closes or late opens for the DAX index to get
            Assert.IsEmpty(generic.BankHolidays);
            Assert.IsEmpty(generic.EarlyCloses);
            Assert.IsEmpty(generic.LateOpens);
            return new SecurityExchangeHours(hours.TimeZone, generic.Holidays, hours.MarketHours.ToDictionary(x => x.Key, x => x.Value),
                hours.EarlyCloses, hours.LateOpens, hours.BankHolidays);
        }

        private static bool IsHkfeFutures(SecurityDatabaseKey key)
        {
            return key.SecurityType == SecurityType.Future && key.Market == Market.HKFE;
        }

        /// <summary>
        /// Gets the hours version 1 has for a date, with the corrections version 2 made to HKFE futures. On the eves of Christmas,
        /// New Year and Lunar New Year, the only early closes of HKFE futures in version 1, they trade until 12:30 instead of 12:00.
        /// There's no after-hours session on the eves, so the Saturday after a Friday eve is closed. And from 2026-07-20 the
        /// after-hours session of HSI futures starts at 17:00 instead of 17:15. Every other segment stays as in version 1
        /// </summary>
        private static LocalMarketHours GetVersion1HoursWithCorrections(SecurityDatabaseKey key, SecurityExchangeHours version1, DateTime date)
        {
            var hours = version1.GetMarketHours(date);
            if (!IsHkfeFutures(key))
            {
                return hours;
            }
            if (IsHkfeFuturesSaturdayAfterEve(key, version1, date))
            {
                return LocalMarketHours.ClosedAllDay(date.DayOfWeek);
            }

            var isEve = version1.EarlyCloses.ContainsKey(date);
            var isHsiFrom1700 = key.Symbol == "HSI" && date >= HsiFutures1700AfterHoursStartDate;
            return new LocalMarketHours(date.DayOfWeek, hours.Segments.Select(segment =>
            {
                if (isEve && segment.State == MarketHoursState.Market && segment.End == version1.EarlyCloses[date])
                {
                    return new MarketHoursSegment(segment.State, segment.Start, HkfeFuturesEveClose);
                }
                if (isHsiFrom1700 && segment.State == MarketHoursState.PostMarket && segment.Start == new TimeSpan(17, 15, 0))
                {
                    return new MarketHoursSegment(segment.State, new TimeSpan(17, 0, 0), segment.End);
                }
                return segment;
            }));
        }

        /// <summary>
        /// Whether a date is the Saturday after a Friday eve of HKFE futures, which version 1 opens for the 00:00-03:00 end of the
        /// eve's after-hours session, and version 2 closes, since there's none
        /// </summary>
        private static bool IsHkfeFuturesSaturdayAfterEve(SecurityDatabaseKey key, SecurityExchangeHours version1, DateTime date)
        {
            return IsHkfeFutures(key) && date.DayOfWeek == DayOfWeek.Saturday && version1.EarlyCloses.ContainsKey(date.AddDays(-1));
        }

        /// <summary>
        /// Whether a date can be one that version 2 got after version 1 stopped being updated: a later date version 1 has nothing for.
        /// What version 1 has for a date still has to match.
        /// </summary>
        private static bool IsAddedLater(SecurityExchangeHours version1, DateTime date)
        {
            return date > Version1LastUpdate && !version1.Holidays.Contains(date)
                && !version1.EarlyCloses.ContainsKey(date) && !version1.LateOpens.ContainsKey(date);
        }

        /// <summary>
        /// Whether the date is a VX holiday session, which version 2 has and version 1, where it's a holiday, doesn't
        /// </summary>
        private static bool IsVersion2OnlySession(SecurityDatabaseKey key, SecurityExchangeHours version1, SecurityExchangeHours current, DateTime date)
        {
            return key.Equals(VxKey) && version1.Holidays.Contains(date) && current.BankHolidays.Contains(date) && !current.Holidays.Contains(date);
        }

        [Test]
        public void WritesTheVersionOfTheFormat()
        {
            var database = Load(SampleDatabase);
            var json = ParseJson(JsonConvert.SerializeObject(database, Formatting.Indented));

            // the root holds the database by the version of the format it's written in
            CollectionAssert.AreEqual(new[] { "2" }, ParseRoot(JsonConvert.SerializeObject(database)).Properties().Select(x => x.Name));
            CollectionAssert.AreEqual(new[] { "calendars", "schedules", "entries" }, json.Properties().Select(x => x.Name));

            // an entry names its schedule. The kinds of day are kept, and the days of the week with the same session are written once
            CollectionAssert.AreEqual(new[] { "future", "equity" }, ((JObject)json["entries"]).Properties().Select(x => x.Name));
            var future = GetEntry(json, "future", "cme", "aaa");
            CollectionAssert.AreEqual(new[] { "market", "tickers", "dataTimeZone", "exchangeTimeZone", "calendars", "bankHolidays", "schedule" },
                future.Properties().Select(x => x.Name));
            CollectionAssert.AreEqual(new[] { "aaa" }, future["tickers"].Values<string>());
            var schedule = (JObject)json["schedules"][future["schedule"].Value<string>()].Single();
            CollectionAssert.AreEqual(new[] { "monday-friday", "half" }, schedule.Properties().Select(x => x.Name));
            Assert.AreEqual("-06:00:00", schedule["monday-friday"][0]["start"].Value<string>());
            Assert.AreEqual("13:00:00", schedule["half"][1]["end"].Value<string>());

            // the calendar holds what each date ends up being for the entry, with the times in the time zone of the entry
            var calendar = json["calendars"][future["calendars"].Single().Value<string>()];
            Assert.AreEqual("America/New_York", calendar["timeZone"].Value<string>());
            // the dates of each kind of day and the dates with the same hours are written together, without dashes
            CollectionAssert.AreEqual(new[] { "overrideLevel", "timeZone", "days", "hours" }.Where(x => calendar[x] != null), ((JObject)calendar).Properties().Select(x => x.Name));
            CollectionAssert.AreEqual(new[] { "half" }, ((JObject)calendar["days"]).Properties().Select(x => x.Name));
            CollectionAssert.AreEqual(new[] { "20250703" }, calendar["days"]["half"].Values<string>());
            Assert.AreEqual(3, calendar["hours"].Count());
            CollectionAssert.AreEqual(new[] { "open", "dates" }, ((JObject)calendar["hours"][0]).Properties().Select(x => x.Name));
            Assert.AreEqual("-04:00:00", calendar["hours"][0]["open"].Value<string>());
            CollectionAssert.AreEqual(new[] { "20250303" }, calendar["hours"][0]["dates"].Values<string>());
            CollectionAssert.AreEqual(new[] { "session", "dates" }, ((JObject)calendar["hours"][1]).Properties().Select(x => x.Name));
            Assert.AreEqual("09:00:00", calendar["hours"][1]["session"][0]["start"].Value<string>());
            CollectionAssert.AreEqual(new[] { "20250304" }, calendar["hours"][1]["dates"].Values<string>());
            CollectionAssert.AreEqual(new[] { "close", "dates" }, ((JObject)calendar["hours"][2]).Properties().Select(x => x.Name));
            Assert.AreEqual("13:00:00", calendar["hours"][2]["close"].Value<string>());
            CollectionAssert.AreEqual(new[] { "20250704" }, calendar["hours"][2]["dates"].Values<string>());

            var bankHolidays = json["calendars"][future["bankHolidays"].Single().Value<string>()];
            Assert.IsNull(bankHolidays["timeZone"]);
            Assert.IsNull(bankHolidays["hours"]);
            CollectionAssert.AreEqual(new[] { "closed" }, ((JObject)bankHolidays["days"]).Properties().Select(x => x.Name));
            CollectionAssert.AreEqual(new[] { "20251013" }, bankHolidays["days"]["closed"].Values<string>());

            // so are the dates each schedule starts
            var equity = GetEntry(json, "equity", "usa", "bbb");
            Assert.IsNull(equity["calendars"]);
            Assert.IsNull(equity["bankHolidays"]);
            var equitySchedule = json["schedules"][equity["schedule"].Value<string>()];
            Assert.AreEqual(2, equitySchedule.Count());
            Assert.IsNull(equitySchedule[0]["from"]);
            Assert.IsNotNull(equitySchedule[0]["monday-friday"]);
            Assert.AreEqual("20250602", equitySchedule[1]["from"].Value<string>());
            Assert.IsNotNull(equitySchedule[1]["monday-thursday"]);
            Assert.AreEqual(2, json["schedules"].Count());
        }

        [Test]
        public void WritesTheScheduleOfEntriesWithTheSameSessionsOnce()
        {
            // the equity gets the sessions of the future
            var database = Load(SampleDatabase.Replace(@"""schedule"": ""equity""", @"""schedule"": ""FUTURE""", StringComparison.InvariantCulture));
            var json = ParseJson(JsonConvert.SerializeObject(database));

            Assert.AreEqual(1, json["schedules"].Count());
            var name = ((JObject)json["schedules"]).Properties().Single().Name;
            Assert.AreEqual(name, GetEntry(json, "future", "cme", "aaa")["schedule"].Value<string>());
            Assert.AreEqual(name, GetEntry(json, "equity", "usa", "bbb")["schedule"].Value<string>());
            AssertAreEqual(database, Load(json.Parent.Parent.ToString()), new DateTime(2024, 12, 1), new DateTime(2026, 2, 1));
        }

        [Test]
        public void RoundTrip()
        {
            var database = Load(SampleDatabase);
            var result = Load(JsonConvert.SerializeObject(database, Formatting.Indented));

            AssertAreEqual(database, result, new DateTime(2024, 12, 1), new DateTime(2026, 2, 1));
        }

        [Test]
        public void DataFolderDatabaseRoundTrip()
        {
            // we read the file so that the entries other tests add to the data folder database are not there
            var database = MarketHoursDatabase.FromFile(Path.Combine(Globals.GetDataFolderPath("market-hours"), MarketHoursDatabase.FileName));
            var json = JsonConvert.SerializeObject(database);
            var result = Load(json);

            AssertAreEqual(database, result, new DateTime(2020, 1, 1), new DateTime(2028, 1, 1));

            // the tickers of a market with the same definition are written as one entry, entries with the same calendar dates share
            // a calendar and entries with the same sessions share a schedule
            var parsed = ParseJson(json);
            var entries = GetEntries(parsed);
            Assert.AreEqual(database.ExchangeHoursListing.Count, entries.Sum(entry => entry["tickers"].Count()));
            Assert.Less(entries.Count, database.ExchangeHoursListing.Count / 3);
            Assert.Less(parsed["calendars"].Count(), entries.Count);
            Assert.Less(parsed["schedules"].Count(), entries.Count);

            // and the dates of a calendar with the same hours are written together
            foreach (var calendar in parsed["calendars"].Children<JProperty>())
            {
                var hours = (calendar.Value["hours"] ?? new JArray()).Select(x => $"{x["open"]} {x["close"]} {x["session"]}").ToList();
                CollectionAssert.AllItemsAreUnique(hours, calendar.Name);
            }
            Assert.Less(parsed["calendars"].Sum(calendar => (calendar.First["hours"] ?? new JArray()).Count()), 2000);
        }

        [Test]
        public void ReadsDatesWithAndWithoutDashes()
        {
            var withoutDashes = Regex.Replace(SampleDatabase, @"(\d{4})-(\d{2})-(\d{2})", "$1$2$3");
            StringAssert.Contains(@"""half"": [""2025-07-03""]", SampleDatabase);
            StringAssert.Contains(@"""half"": [""20250703""]", withoutDashes);
            StringAssert.Contains(@"""dates"": [""20250704""]", withoutDashes);
            StringAssert.Contains(@"""from"": ""20250602""", withoutDashes);

            var database = Load(SampleDatabase);
            var result = Load(withoutDashes);

            AssertAreEqual(database, result, new DateTime(2024, 12, 1), new DateTime(2026, 2, 1));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void IsNotCaseSensitive(bool upperCase)
        {
            // property names, calendar names, kinds of day, days of the week, time zones, states, security types, markets and tickers
            var otherCase = upperCase ? SampleDatabase.ToUpperInvariant() : SampleDatabase.ToLowerInvariant();
            StringAssert.Contains(upperCase ? @"""FUTURE"": [" : @"""future"": [", otherCase);
            StringAssert.Contains(upperCase ? @"""MARKET"": ""CME""" : @"""market"": ""cme""", otherCase);
            StringAssert.Contains(upperCase ? @"""TICKERS"": [""AAA""]" : @"""tickers"": [""aaa""]", otherCase);
            StringAssert.Contains(upperCase ? @"""EXCHANGETIMEZONE"": ""AMERICA/NEW_YORK""" : @"""exchangetimezone"": ""america/new_york""", otherCase);
            StringAssert.Contains(upperCase ? @"""STATE"": ""PREMARKET""" : @"""state"": ""premarket""", otherCase);

            var database = Load(SampleDatabase);
            var result = Load(otherCase);

            AssertAreEqual(database, result, new DateTime(2024, 12, 1), new DateTime(2026, 2, 1), ignoreCase: true);
            Assert.AreEqual(TimeZones.NewYork, result.GetExchangeHours(Market.CME, "AAA", SecurityType.Future).TimeZone);
            Assert.AreEqual(TimeZones.Utc, result.GetDataTimeZone(Market.CME, "aaa", SecurityType.Future));
        }

        [TestCase("utc-05", "UTC-05")]
        [TestCase("Utc", "UTC")]
        [TestCase("asia/hong_kong", "Asia/Hong_Kong")]
        [TestCase(" America/Chicago ", "America/Chicago")]
        public void TimeZoneIsNotCaseSensitive(string timeZone, string expected)
        {
            var database = SampleDatabase.Replace(@"""exchangeTimeZone"": ""America/New_York"",
        ""calendars""", $@"""exchangeTimeZone"": ""{timeZone}"",
        ""calendars""", StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, database);

            var result = Load(database);

            Assert.AreEqual(expected, result.GetExchangeHours(Market.CME, "AAA", SecurityType.Future).TimeZone.Id);
        }

        [Test]
        public void TimeZoneHasToBeValid()
        {
            var database = SampleDatabase.Replace(@"""dataTimeZone"": ""UTC""", @"""dataTimeZone"": ""America/Nowhere""", StringComparison.InvariantCulture);

            var exception = Assert.Throws<FormatException>(() => Load(database));
            StringAssert.Contains("future-cme-aaa", exception.Message);
            StringAssert.Contains("'America/Nowhere' is not a valid time zone", exception.Message);
        }

        [Test]
        public void DateHasToBeValid()
        {
            var database = SampleDatabase.Replace(@"""2025-10-13""", @"""2025/10/13""", StringComparison.InvariantCulture);

            var exception = Assert.Throws<FormatException>(() => Load(database));
            StringAssert.Contains("calendar 'banks'", exception.Message);
            StringAssert.Contains("'2025/10/13' is not a valid date", exception.Message);
        }

        [Test]
        public void CalendarDefinedTwiceIsLoggedAndTheFirstOneIsUsed()
        {
            // names are not case sensitive, so these two are the same calendar
            var duplicated = SampleDatabase.Replace(@"""banks"": {", @"""Exchange"": { ""days"": { ""closed"": [""2025-02-03""] } }, ""banks"": {", StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, duplicated);

            var database = Load(SampleDatabase);
            MarketHoursDatabase result = null;
            var errors = GetErrorLogs(() => result = Load(duplicated));

            Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
            StringAssert.Contains("calendar 'Exchange' is defined more than once", errors[0]);
            AssertAreEqual(database, result, new DateTime(2024, 12, 1), new DateTime(2026, 2, 1));
        }

        [Test]
        public void CalendarWithTheHighestOverrideLevelIsUsedWhateverTheOrderOfTheEntry()
        {
            var reversed = SampleDatabase.Replace(@"""calendars"": [""exchange"", ""product""]", @"""calendars"": [""product"", ""exchange""]", StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, reversed);

            var database = Load(SampleDatabase);
            MarketHoursDatabase result = null;
            var errors = GetErrorLogs(() => result = Load(reversed));

            Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors));
            AssertAreEqual(database, result, new DateTime(2024, 12, 1), new DateTime(2026, 2, 1));
        }

        // nothing says which of the two calendars overrides the other, so the first one of the entry is used: Friday the 4th of July
        // is closed in the 'exchange' calendar and closes at 12:00 Chicago time in the 'product' one
        [TestCase(@"""calendars"": [""exchange"", ""product""]", "Friday: Closed")]
        [TestCase(@"""calendars"": [""product"", ""exchange""]", "Friday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-13:00:00")]
        public void CalendarsOfTheSameOverrideLevelThatDifferAreLoggedAndTheFirstOneIsUsed(string calendars, string expected)
        {
            var sameLevel = SampleDatabase.Replace(@"""overrideLevel"": 1,", string.Empty, StringComparison.InvariantCulture)
                .Replace(@"""calendars"": [""exchange"", ""product""]", calendars, StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, sameLevel);

            MarketHoursDatabase result = null;
            var errors = GetErrorLogs(() => result = Load(sameLevel));

            Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
            StringAssert.Contains("entry 'future-cme-aaa' uses calendars", errors[0]);
            StringAssert.Contains("'exchange'", errors[0]);
            StringAssert.Contains("'product'", errors[0]);
            // the 1st of January and the 4th of July
            StringAssert.Contains("have the same override level and differ on 2 date(s)", errors[0]);

            var hours = result.GetExchangeHours(Market.CME, "AAA", SecurityType.Future);
            Assert.AreEqual(expected, ToString(hours.GetMarketHours(new DateTime(2025, 7, 4))));
            // the dates that are in one of the calendars only are not affected
            Assert.AreEqual("Tuesday: Market 09:00:00-11:00:00 | PreMarket 18:00:00-1.00:00:00", ToString(hours.GetMarketHours(new DateTime(2025, 3, 4))));
        }

        [Test]
        public void CalendarsOfTheSameOverrideLevelThatSayTheSameAreNotLogged()
        {
            // the 'other' calendar says the same as the 'exchange' one about the 3rd and the 4th of July, and adds Christmas
            var database = SampleDatabase
                .Replace(@"""banks"": {", @"""other"": { ""days"": { ""HALF"": [""2025-07-03""], ""closed"": [""20250704"", ""2025-12-25""] } }, ""banks"": {", StringComparison.InvariantCulture)
                .Replace(@"""calendars"": [""exchange"", ""product""]", @"""calendars"": [""product"", ""other"", ""exchange""]", StringComparison.InvariantCulture);

            MarketHoursDatabase result = null;
            var errors = GetErrorLogs(() => result = Load(database));

            Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors));
            var hours = result.GetExchangeHours(Market.CME, "AAA", SecurityType.Future);
            CollectionAssert.AreEquivalent(new[] { new DateTime(2025, 12, 25) }, hours.Holidays);
            Assert.AreEqual("Thursday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-13:00:00 | PreMarket 18:00:00-1.00:00:00", ToString(hours.GetMarketHours(new DateTime(2025, 7, 3))));
            // the 'product' calendar has a higher level than the other two
            Assert.AreEqual("Friday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-13:00:00", ToString(hours.GetMarketHours(new DateTime(2025, 7, 4))));
        }

        [Test]
        public void DataFolderCalendarsOfAnEntryHaveDifferentOverrideLevels()
        {
            // an entry uses the calendar of its market and the one of its product, which overrides it
            var path = Path.Combine(Globals.GetDataFolderPath("market-hours"), MarketHoursDatabase.FileName);
            var json = ParseJson(File.ReadAllText(path));

            var overriding = 0;
            foreach (var entry in GetEntries(json))
            {
                var levels = (entry["calendars"] ?? new JArray())
                    .Select(name => json["calendars"][name.Value<string>()]["overrideLevel"]?.Value<int>() ?? 0).ToList();
                CollectionAssert.AllItemsAreUnique(levels, $"{entry["market"]} {entry["tickers"][0]}");
                overriding += levels.Count(level => level > 0) * entry["tickers"].Count();
            }
            Assert.Greater(overriding, 200);
        }

        [Test]
        public void ScheduleDefinedTwiceIsLoggedAndTheFirstOneIsUsed()
        {
            // names are not case sensitive, so these two are the same schedule
            var duplicated = ReplaceFirst(SampleDatabase, @"""equity"": [",
                @"""Future"": [ { ""monday"": [ { ""start"": ""10:00:00"", ""end"": ""11:00:00"", ""state"": ""market"" } ] } ], ""equity"": [");
            Assert.AreNotEqual(SampleDatabase, duplicated);

            var database = Load(SampleDatabase);
            MarketHoursDatabase result = null;
            var errors = GetErrorLogs(() => result = Load(duplicated));

            Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
            StringAssert.Contains("schedule 'Future' is defined more than once", errors[0]);
            AssertAreEqual(database, result, new DateTime(2024, 12, 1), new DateTime(2026, 2, 1));
        }

        [Test]
        public void EntriesThatNameAScheduleShareIt()
        {
            // the equity gets the sessions of the future. It has no calendars, so nothing of its own uses the session of the 'half'
            // kind of day: the calendar of another entry does, so it's not what a typo looks like
            var shared = SampleDatabase.Replace(@"""schedule"": ""equity""", @"""schedule"": ""FUTURE""", StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, shared);

            MarketHoursDatabase result = null;
            var errors = GetErrorLogs(() => result = Load(shared));

            Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors));
            var future = result.GetExchangeHours(Market.CME, "AAA", SecurityType.Future);
            var equity = result.GetExchangeHours(Market.USA, "BBB", SecurityType.Equity);
            Assert.AreEqual(1, equity.Schedules.Count);
            Assert.AreSame(future.Schedules[0], equity.Schedules[0]);
            Assert.AreEqual("Friday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-17:00:00", ToString(equity.GetMarketHours(new DateTime(2025, 1, 10))));
            // the dates are the ones of the calendars of each entry
            Assert.AreEqual("Thursday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-17:00:00 | PreMarket 18:00:00-1.00:00:00", ToString(equity.GetMarketHours(new DateTime(2025, 7, 3))));
            Assert.AreEqual("Thursday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-13:00:00 | PreMarket 18:00:00-1.00:00:00", ToString(future.GetMarketHours(new DateTime(2025, 7, 3))));
        }

        [TestCase(@"""schedule"": ""equity""", @"""schedule"": ""missing""", "Schedule 'missing' is not defined")]
        [TestCase(@"""schedule"": ""equity""", @"""schedule"": """"", "the name of its 'schedule' is expected")]
        // the sessions are not written in the entry, which names its schedule
        [TestCase(@"""schedule"": ""equity""", @"""schedules"": [ { ""monday-friday"": [ { ""start"": ""09:30:00"", ""end"": ""16:00:00"", ""state"": ""market"" } ] } ]",
            "the name of its 'schedule' is expected")]
        public void EntryHasToNameADefinedSchedule(string text, string invalid, string expectedError)
        {
            var database = SampleDatabase.Replace(text, invalid, StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, database);

            var exception = Assert.Throws<FormatException>(() => Load(database));
            StringAssert.Contains("equity-usa-bbb", exception.Message);
            StringAssert.Contains(expectedError, exception.Message);
        }

        [Test]
        public void DataFolderCalendarsAndSchedulesAreUsed()
        {
            // what no entry names is never read, so it's not kept up to date either
            var path = Path.Combine(Globals.GetDataFolderPath("market-hours"), MarketHoursDatabase.FileName);
            var json = ParseJson(File.ReadAllText(path));
            var entries = GetEntries(json);

            var calendars = entries.SelectMany(entry => (entry["calendars"] ?? new JArray()).Concat(entry["bankHolidays"] ?? new JArray()))
                .Select(x => x.Value<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            CollectionAssert.IsEmpty(json["calendars"].Children<JProperty>().Select(x => x.Name).Where(x => !calendars.Contains(x)));

            var schedules = entries.Select(entry => entry["schedule"].Value<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            CollectionAssert.IsEmpty(json["schedules"].Children<JProperty>().Select(x => x.Name).Where(x => !schedules.Contains(x)));
            Assert.Less(schedules.Count, entries.Count);
        }

        [Test]
        public void TickerDefinedTwiceIsLoggedAndTheFirstOneIsUsed()
        {
            // the market and the ticker are not case sensitive, so these two entries are for the same ticker
            var duplicated = SampleDatabase.Replace(EquityEntry, @"      { ""market"": ""USA"", ""tickers"": [""BBB""], ""dataTimeZone"": ""UTC"", ""exchangeTimeZone"": ""UTC"", ""schedule"": ""future"" },
" + EquityEntry, StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, duplicated);

            MarketHoursDatabase result = null;
            var errors = GetErrorLogs(() => result = Load(duplicated));

            Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
            StringAssert.Contains("entry 'equity-usa-bbb' is defined more than once", errors[0]);
            Assert.AreEqual(2, result.ExchangeHoursListing.Count);
            Assert.AreEqual(TimeZones.Utc, result.GetExchangeHours(Market.USA, "BBB", SecurityType.Equity).TimeZone);
        }

        [Test]
        public void TickerListedTwiceInAnEntryIsLogged()
        {
            var duplicated = SampleDatabase.Replace(@"""tickers"": [""bbb""]", @"""tickers"": [""bbb"", ""ccc"", ""BBB""]", StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, duplicated);

            MarketHoursDatabase result = null;
            var errors = GetErrorLogs(() => result = Load(duplicated));

            Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
            StringAssert.Contains("entry 'equity-usa-BBB' is defined more than once", errors[0]);
            CollectionAssert.AreEquivalent(new[] { "Future-cme-AAA", "Equity-usa-BBB", "Equity-usa-CCC" }, result.ExchangeHoursListing.Select(x => x.Key.ToString()));
        }

        [Test]
        public void EntryCanBeForManyTickers()
        {
            // the tickers and the wildcard of a market that are defined the same way are written once. The property that
            // is not known is there to check that what the entry defines is read once, not once per ticker
            var shared = SampleDatabase.Replace(@"""tickers"": [""aaa""],", @"""tickers"": [""aaa"", ""ccc"", ""*""], ""calender"": [],", StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, shared);

            var expected = Load(SampleDatabase).GetExchangeHours(Market.CME, "AAA", SecurityType.Future);
            MarketHoursDatabase result = null;
            var errors = GetErrorLogs(() => result = Load(shared));

            Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
            StringAssert.Contains("has the property 'calender'", errors[0]);
            CollectionAssert.AreEquivalent(new[] { "Future-cme-AAA", "Future-cme-CCC", "Future-cme-[*]", "Equity-usa-BBB" }, result.ExchangeHoursListing.Select(x => x.Key.ToString()));

            var first = result.GetExchangeHours(Market.CME, "AAA", SecurityType.Future);
            var second = result.GetExchangeHours(Market.CME, "CCC", SecurityType.Future);
            // a ticker without an entry gets the one of the wildcard
            var wildcard = result.GetExchangeHours(Market.CME, "ZZZ", SecurityType.Future);
            foreach (var hours in new[] { first, second, wildcard })
            {
                Assert.AreEqual(expected.TimeZone, hours.TimeZone);
                CollectionAssert.AreEquivalent(expected.Holidays, hours.Holidays);
                CollectionAssert.AreEquivalent(expected.BankHolidays, hours.BankHolidays);
                CollectionAssert.AreEquivalent(expected.EarlyCloses, hours.EarlyCloses);
                CollectionAssert.AreEquivalent(expected.LateOpens, hours.LateOpens);
                for (var date = new DateTime(2024, 12, 1); date < new DateTime(2026, 2, 1); date = date.AddDays(1))
                {
                    Assert.AreEqual(ToString(expected.GetMarketHours(date)), ToString(hours.GetMarketHours(date)));
                }
                // they share the schedules, which don't change once they are built
                Assert.AreSame(first.Schedules[0], hours.Schedules[0]);
            }

            // each ticker has its own entry, so changing the one of a ticker leaves the others as they were
            Assert.AreNotSame(first, second);
            Assert.AreNotSame(first, wildcard);
            result.SetEntryAlwaysOpen(Market.CME, "AAA", SecurityType.Future, TimeZones.Utc);
            Assert.IsTrue(result.GetExchangeHours(Market.CME, "AAA", SecurityType.Future).IsMarketAlwaysOpen);
            Assert.IsFalse(result.GetExchangeHours(Market.CME, "CCC", SecurityType.Future).IsMarketAlwaysOpen);
            Assert.IsFalse(result.GetExchangeHours(Market.CME, "ZZZ", SecurityType.Future).IsMarketAlwaysOpen);
            Assert.AreEqual(TimeZones.NewYork, result.GetExchangeHours(Market.CME, "CCC", SecurityType.Future).TimeZone);
        }

        [TestCase(@"""market"": ""usa"",", "", TestName = "EntryHasToHaveItsMarketAndTickers(no market)")]
        [TestCase(@"""market"": ""usa"",", @"""market"": """",", TestName = "EntryHasToHaveItsMarketAndTickers(empty market)")]
        [TestCase(@"""market"": ""usa"",", @"""market"": [""usa""],", TestName = "EntryHasToHaveItsMarketAndTickers(market is a list)")]
        [TestCase(@"""tickers"": [""bbb""],", "", TestName = "EntryHasToHaveItsMarketAndTickers(no tickers)")]
        [TestCase(@"""tickers"": [""bbb""],", @"""tickers"": [],", TestName = "EntryHasToHaveItsMarketAndTickers(empty tickers)")]
        [TestCase(@"""tickers"": [""bbb""],", @"""tickers"": ""bbb"",", TestName = "EntryHasToHaveItsMarketAndTickers(tickers is not a list)")]
        [TestCase(@"""tickers"": [""bbb""],", @"""tickers"": [""bbb"", """"],", TestName = "EntryHasToHaveItsMarketAndTickers(empty ticker)")]
        [TestCase(@"""tickers"": [""bbb""],", @"""tickers"": [""bbb"", 5],", TestName = "EntryHasToHaveItsMarketAndTickers(ticker is a number)")]
        [TestCase(@"""tickers"": [""bbb""],", @"""tickers"": [[""bbb""]],", TestName = "EntryHasToHaveItsMarketAndTickers(ticker is a list)")]
        public void EntryHasToHaveItsMarketAndTickers(string text, string invalid)
        {
            var database = SampleDatabase.Replace(text, invalid, StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, database);

            // they say what the entry is for, so the database is not read without them
            var exception = Assert.Throws<FormatException>(() => JsonConvert.DeserializeObject<MarketHoursDatabase>(database));
            StringAssert.Contains("entry number 1 of 'equity' is expected to have its 'market' and the list of its 'tickers'", exception.Message);
        }

        [TestCase(@"""equity"": [", @"""equity"": { ""usa"": [", "]", "] }", "the entries of 'equity' are expected as a list")]
        [TestCase(@"""equity"": [", @"""equity"": [ 5,", null, null, "entry number 1 of 'equity' is expected to be an object")]
        [TestCase(@"""equity"": [", @"""equity"": [ { ""market"": ""usa"", ""tickers"": [""ccc""] }, [ ],", null, null, "entry number 2 of 'equity' is expected to be an object")]
        public void EntriesOfASecurityTypeAreAListOfObjects(string text, string invalid, string end, string invalidEnd, string expectedError)
        {
            // the entries of the equity are the last ones of the sample, which has a schedule with the same name before them
            var database = ReplaceLast(SampleDatabase, text, invalid);
            if (end != null)
            {
                database = ReplaceLast(database, end, invalidEnd);
            }
            Assert.AreNotEqual(SampleDatabase, database);

            var exception = Assert.Throws<FormatException>(() => JsonConvert.DeserializeObject<MarketHoursDatabase>(database));
            StringAssert.Contains(expectedError, exception.Message);
        }

        [Test]
        public void DatabaseThatEndsBeforeItIsCompleteIsNotRead()
        {
            // like a file that was not fully written. Wherever it ends it's an error: what was read so far is not used,
            // it would be a database that misses entries
            Assert.DoesNotThrow(() => Load(SampleDatabase));
            var read = new List<int>();
            for (var length = 1; length < SampleDatabase.Length; length++)
            {
                try
                {
                    Load(SampleDatabase.Substring(0, length));
                    read.Add(length);
                }
                catch (Exception exception) when (exception is FormatException or JsonException)
                {
                    // expected
                }
            }
            Assert.IsEmpty(read, $"read with a length of {string.Join(", ", read.Take(10))} out of {SampleDatabase.Length}");
        }

        [Test]
        public void Version1DatabaseThatEndsBeforeItIsCompleteIsNotRead()
        {
            const string version1 = @"{ ""entries"": { ""Equity-usa-[*]"": { ""dataTimeZone"": ""America/New_York"", ""exchangeTimeZone"": ""America/New_York"",
  ""monday"": [ { ""start"": ""09:30:00"", ""end"": ""16:00:00"", ""state"": ""market"" } ], ""holidays"": [ ""1/1/2025"" ] } } }";
            Assert.AreEqual(1, Load(version1).ExchangeHoursListing.Count);
            var read = new List<int>();
            for (var length = 1; length < version1.Length; length++)
            {
                try
                {
                    Load(version1.Substring(0, length));
                    read.Add(length);
                }
                catch (Exception exception) when (exception is FormatException or JsonException)
                {
                    // expected
                }
            }
            Assert.IsEmpty(read, $"read with a length of {string.Join(", ", read.Take(10))} out of {version1.Length}");
        }

        [Test]
        public void SecurityTypeListedTwiceIsLoggedAndAllItsEntriesAreUsed()
        {
            // names are not case sensitive, so the entries of the future are listed twice
            var database = ReplaceLast(SampleDatabase, @"""equity"": [", @"""FUTURE"": [
      { ""market"": ""cme"", ""tickers"": [""ccc""], ""dataTimeZone"": ""UTC"", ""exchangeTimeZone"": ""UTC"", ""schedule"": ""equity"" }
    ],
    ""equity"": [");
            Assert.AreNotEqual(SampleDatabase, database);

            MarketHoursDatabase result = null;
            var errors = GetErrorLogs(() => result = Load(database));

            Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
            StringAssert.Contains("the entries of 'FUTURE' are listed more than once, all of them are used", errors[0]);
            CollectionAssert.AreEquivalent(new[] { "Future-cme-AAA", "Future-cme-CCC", "Equity-usa-BBB" }, result.ExchangeHoursListing.Select(x => x.Key.ToString()));
        }

        [Test]
        public void EntriesOfASecurityTypeThatIsNotKnownAreLeftOut()
        {
            // like the ones of a security type a later version of Lean adds, whatever they hold
            var database = ReplaceLast(SampleDatabase, @"""equity"": [", @"""perpetual"": [
      { ""market"": ""cme"", ""tickers"": [""ccc""], ""dataTimeZone"": ""UTC"", ""exchangeTimeZone"": ""UTC"", ""schedule"": ""equity"" }, 5, { }
    ],
    ""equity"": [");
            Assert.AreNotEqual(SampleDatabase, database);

            var result = Load(database);

            CollectionAssert.AreEquivalent(new[] { "Future-cme-AAA", "Equity-usa-BBB" }, result.ExchangeHoursListing.Select(x => x.Key.ToString()));
        }

        [Test]
        public void WritesTheTickersOfAMarketWithTheSameDefinitionAsOneEntry()
        {
            // two more tickers of the equity market and one of another market, which is defined the same way
            var database = Load(SampleDatabase
                .Replace(EquityEntry, @"      { ""market"": ""india"", ""tickers"": [""ddd""], ""dataTimeZone"": ""America/New_York"", ""exchangeTimeZone"": ""America/New_York"", ""schedule"": ""equity"" },
" + EquityEntry, StringComparison.InvariantCulture)
                .Replace(@"""tickers"": [""bbb""],", @"""tickers"": [""bbb"", ""ccc"", ""*""],", StringComparison.InvariantCulture));
            Assert.AreEqual(5, database.ExchangeHoursListing.Count);

            var json = ParseJson(JsonConvert.SerializeObject(database));

            Assert.AreEqual(2, json["entries"]["equity"].Count());
            CollectionAssert.AreEquivalent(new[] { "bbb", "ccc", "*" }, GetEntry(json, "equity", "usa", "bbb")["tickers"].Values<string>());
            CollectionAssert.AreEqual(new[] { "ddd" }, GetEntry(json, "equity", "india", "ddd")["tickers"].Values<string>());
            // they all share the schedule
            Assert.AreEqual(2, json["schedules"].Count());
            AssertAreEqual(database, Load(json.Parent.Parent.ToString()), new DateTime(2024, 12, 1), new DateTime(2026, 2, 1));
        }

        [TestCase(HalfSession, @"""friday"": [ { ""start"": ""10:00:00"", ""end"": ""11:00:00"", ""state"": ""market"" } ], ""half"": [",
            "defines the session of Friday more than once", 2, "Friday: Closed")]
        [TestCase(HalfSession, @"""HALF"": [ { ""start"": ""10:00:00"", ""end"": ""11:00:00"", ""state"": ""market"" } ], ""Half"": [",
            "defines the 'Half' session more than once", 2, "Friday: Closed")]
        [TestCase(@"""from"": ""2025-06-02"",
        ""monday-thursday""", @"""monday-thursday""",
            "schedule 'equity' defines its sessions without a start date more than once", 1, "Friday: Market 09:30:00-16:00:00")]
        [TestCase(@"""equity"": [
      {
        ""monday-friday"": [ { ""start"": ""09:30:00""", @"""equity"": [
      {
        ""from"": ""20250602"",
        ""monday-friday"": [ { ""start"": ""09:30:00""",
            "schedule 'equity' defines its sessions from 20250602 more than once", 1, "Friday: Market 09:30:00-16:00:00")]
        public void SessionOrScheduleDefinedTwiceIsLoggedAndTheFirstOneIsUsed(string text, string duplicate, string expectedError,
            int expectedEquitySchedules, string expectedEquityHours)
        {
            var duplicated = SampleDatabase.Replace(text, duplicate, StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, duplicated);

            MarketHoursDatabase result = null;
            var errors = GetErrorLogs(() => result = Load(duplicated));

            Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
            StringAssert.Contains(expectedError, errors[0]);

            // the first definition is the one used: the session of Friday of the future, and the first schedule of the equity
            var future = result.GetExchangeHours(Market.CME, "AAA", SecurityType.Future);
            Assert.AreEqual("Friday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-17:00:00", ToString(future.GetMarketHours(new DateTime(2025, 1, 10))));
            var equity = result.GetExchangeHours(Market.USA, "BBB", SecurityType.Equity);
            Assert.AreEqual(expectedEquitySchedules, equity.Schedules.Count);
            Assert.AreEqual(expectedEquityHours, ToString(equity.GetMarketHours(new DateTime(2025, 6, 6))));
        }

        [Test]
        public void DataFolderDatabaseLogsNoErrors()
        {
            // what the file defines more than once is logged as an error, and so are the security types that are not known
            var path = Path.Combine(Globals.GetDataFolderPath("market-hours"), MarketHoursDatabase.FileName);
            var errors = GetErrorLogs(() => Build(MarketHoursDatabase.FromFile(path)));

            Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors));
        }

        [Test]
        public void DataFolderDatabaseNamesAreInLowerCase()
        {
            // names are not case sensitive and the file has them in lower case, so there is one way to write each.
            // Time zones keep the spelling of their id
            var path = Path.Combine(Globals.GetDataFolderPath("market-hours"), MarketHoursDatabase.FileName);
            var names = GetNames(ParseJson(File.ReadAllText(path)));

            Assert.Greater(names.Count, 1500);
            CollectionAssert.IsEmpty(names.Where(name => name != name.ToLowerInvariant()).Take(5));
            CollectionAssert.Contains(names, "indexoption");
            CollectionAssert.Contains(names, "interactivebrokers");
            CollectionAssert.Contains(names, "es");
            CollectionAssert.Contains(names, "future-cme-es");
            CollectionAssert.Contains(names, "earlyclose");
        }

        [Test]
        public void WritesNamesInLowerCase()
        {
            var database = Load(SampleDatabase.ToUpperInvariant());
            var json = ParseJson(JsonConvert.SerializeObject(database));

            var names = GetNames(json);
            CollectionAssert.IsEmpty(names.Where(name => name != name.ToLowerInvariant()));
            CollectionAssert.AreEquivalent(new[] { "future", "equity" }, ((JObject)json["entries"]).Properties().Select(x => x.Name));
            Assert.AreEqual("cme", GetEntry(json, "future", "cme", "aaa")["market"].Value<string>());
            // the session of the kind of day and its dates
            Assert.AreEqual(2, names.Count(name => name == "half"));
            // time zones are written with the spelling of their id
            Assert.AreEqual("America/New_York", GetEntry(json, "future", "cme", "aaa")["exchangeTimeZone"].Value<string>());
            AssertAreEqual(Load(SampleDatabase), Load(json.Parent.Parent.ToString()), new DateTime(2024, 12, 1), new DateTime(2026, 2, 1));
        }

        [Test]
        public void EntryKeysAreTheOnesOfLeanWhateverTheirCaseInTheFile()
        {
            // the file has 'future-cme-aaa' and Lean lists the entry as 'Future-cme-AAA', as it always did
            foreach (var json in new[] { SampleDatabase, SampleDatabase.ToUpperInvariant() })
            {
                var database = Load(json);
                CollectionAssert.AreEquivalent(new[] { "Future-cme-AAA", "Equity-usa-BBB" }, database.ExchangeHoursListing.Select(x => x.Key.ToString()));
            }

            var path = Path.Combine(Globals.GetDataFolderPath("market-hours"), MarketHoursDatabase.FileName);
            var keys = MarketHoursDatabase.FromFile(path).ExchangeHoursListing.Select(x => x.Key).ToList();
            Assert.Greater(keys.Count, 500);
            Assert.IsTrue(keys.All(key => key.Market == key.Market.ToLowerInvariant() && key.Symbol == key.Symbol.ToUpperInvariant()));
            CollectionAssert.Contains(keys.Select(key => key.ToString()), "Future-cme-ES");
        }

        [TestCase("null")]
        [TestCase("[ ]")]
        [TestCase(@"""closed""")]
        public void CalendarHasToBeAnObject(string calendar)
        {
            var database = SampleDatabase.Replace(@"""exchange"": {
      ""days"": { ""closed"": [""2025-01-01"", ""2025-07-04""], ""half"": [""2025-07-03""] }
    },", $@"""exchange"": {calendar},", StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, database);

            // the calendar is read when the entry that names it is used
            var result = JsonConvert.DeserializeObject<MarketHoursDatabase>(database);
            Assert.IsNotNull(result.GetExchangeHours(Market.USA, "BBB", SecurityType.Equity));
            var exception = Assert.Throws<FormatException>(() => result.GetExchangeHours(Market.CME, "AAA", SecurityType.Future));
            StringAssert.Contains("future-cme-aaa", exception.Message);
            StringAssert.Contains("calendar 'exchange'", exception.Message);
        }

        [Test]
        public void DataFolderDatabaseDatesHaveNoDashes()
        {
            var path = Path.Combine(Globals.GetDataFolderPath("market-hours"), MarketHoursDatabase.FileName);
            var json = ParseJson(File.ReadAllText(path));

            var dates = json["calendars"].Children<JProperty>().SelectMany(calendar =>
                    (calendar.Value["days"] ?? new JObject()).Children<JProperty>().SelectMany(kind => kind.Value.Values<string>())
                        .Concat((calendar.Value["hours"] ?? new JArray()).SelectMany(hours => hours["dates"].Values<string>())))
                .Concat(json["schedules"].Children<JProperty>().SelectMany(schedule => schedule.Value.Select(x => x["from"]).Where(x => x != null).Select(x => x.Value<string>())))
                .ToList();

            Assert.Greater(dates.Count, 10000);
            Assert.IsTrue(dates.All(date => date.Length == 8 && date.All(char.IsDigit)), string.Join(",", dates.Where(date => date.Length != 8).Take(5)));
        }

        [Test]
        public void EntryOfATickerWithDashesIsWrittenAndReadBack()
        {
            var database = Load(SampleDatabase);
            // like the entry of a user defined universe. The market and the tickers of an entry are written on their own, so
            // unlike the keys of version 1, which joined them with dashes, any ticker can be read back
            const string ticker = "QC-UNIVERSE-USERDEFINED-USA-EQUITY";
            database.SetEntryAlwaysOpen(Market.USA, ticker, SecurityType.Equity, TimeZones.NewYork);
            Assert.AreEqual(3, database.ExchangeHoursListing.Count);

            var json = JsonConvert.SerializeObject(database);
            MarketHoursDatabase result = null;
            var errors = GetErrorLogs(() => result = Load(json));

            Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors));
            // names are written in lower case
            CollectionAssert.AreEqual(new[] { ticker.ToLowerInvariant() }, GetEntry(ParseJson(json), "equity", "usa", ticker.ToLowerInvariant())["tickers"].Values<string>());
            CollectionAssert.AreEquivalent(database.ExchangeHoursListing.Select(x => x.Key.ToString()), result.ExchangeHoursListing.Select(x => x.Key.ToString()));
            Assert.IsTrue(result.GetExchangeHours(Market.USA, ticker, SecurityType.Equity).IsMarketAlwaysOpen);
            Assert.IsFalse(result.GetExchangeHours(Market.USA, "BBB", SecurityType.Equity).IsMarketAlwaysOpen);
        }

        [Test]
        public void Version1DatabaseIsWrittenInTheCurrentVersion()
        {
            var path = Path.Combine(Globals.GetDataFolderPath("market-hours"), MarketHoursDatabase.FileNameV1);
            var database = MarketHoursDatabase.FromFile(path);
            var json = JsonConvert.SerializeObject(database);
            var result = Load(json);

            CollectionAssert.AreEqual(new[] { "2" }, ParseRoot(json).Properties().Select(x => x.Name));
            AssertAreEqual(database, result, new DateTime(2020, 1, 1), new DateTime(2028, 1, 1));
        }

        [Test]
        public void ReadsVersion1File()
        {
            var path = Path.Combine(Globals.GetDataFolderPath("market-hours"), MarketHoursDatabase.FileNameV1);
            var hours = MarketHoursDatabase.FromFile(path).GetExchangeHours(Market.USA, Symbols.SPY, SecurityType.Equity);

            Assert.AreEqual(1, hours.Schedules.Count);
            Assert.AreEqual("Sunday: Closed", ToString(hours.GetMarketHours(new DateTime(2026, 12, 6))));
        }

        // the week before the change, Sunday has no session and the day ends at 20:00
        [TestCase("2026-11-29", "")]
        [TestCase("2026-11-30", "PreMarket 04:00:00-09:30:00 | Market 09:30:00-16:00:00 | PostMarket 16:00:00-20:00:00")]
        // an early close day before the change is the version 1 one: no post market
        [TestCase("2026-11-27", "PreMarket 04:00:00-09:30:00 | Market 09:30:00-13:00:00")]
        [TestCase("2026-12-04", "PreMarket 04:00:00-09:30:00 | Market 09:30:00-16:00:00 | PostMarket 16:00:00-20:00:00")]
        [TestCase("2026-12-05", "")]
        // the session of the first trade date, Monday the 7th, starts Sunday at 21:00
        [TestCase("2026-12-06", "Overnight 21:00:00-1.00:00:00")]
        [TestCase("2026-12-07", "Overnight 00:00:00-04:00:00 | PreMarket 04:00:00-09:30:00 | Market 09:30:00-16:00:00 | PostMarket 16:00:00-20:00:00 | Overnight 21:00:00-1.00:00:00")]
        // Friday ends at 20:00, there is no session for Saturday
        [TestCase("2026-12-11", "Overnight 00:00:00-04:00:00 | PreMarket 04:00:00-09:30:00 | Market 09:30:00-16:00:00 | PostMarket 16:00:00-20:00:00")]
        [TestCase("2026-12-12", "")]
        [TestCase("2026-12-13", "Overnight 21:00:00-1.00:00:00")]
        // Christmas eve is an early close day: regular hours end at 13:00, the late session at 17:00. Friday the 25th has no session,
        // so nothing opens Thursday evening and trading resumes Sunday at 21:00
        [TestCase("2026-12-23", "Overnight 00:00:00-04:00:00 | PreMarket 04:00:00-09:30:00 | Market 09:30:00-16:00:00 | PostMarket 16:00:00-20:00:00 | Overnight 21:00:00-1.00:00:00")]
        [TestCase("2026-12-24", "Overnight 00:00:00-04:00:00 | PreMarket 04:00:00-09:30:00 | Market 09:30:00-13:00:00 | PostMarket 13:00:00-17:00:00")]
        [TestCase("2026-12-25", "")]
        [TestCase("2026-12-27", "Overnight 21:00:00-1.00:00:00")]
        // New Year's day is a Friday: Thursday is a full day through 20:00 and trading resumes Sunday at 21:00
        [TestCase("2026-12-31", "Overnight 00:00:00-04:00:00 | PreMarket 04:00:00-09:30:00 | Market 09:30:00-16:00:00 | PostMarket 16:00:00-20:00:00")]
        [TestCase("2027-01-01", "")]
        [TestCase("2027-01-03", "Overnight 21:00:00-1.00:00:00")]
        // Martin Luther King day is a Monday: no session Sunday evening, Tuesday's session opens Monday at 21:00
        [TestCase("2027-01-15", "Overnight 00:00:00-04:00:00 | PreMarket 04:00:00-09:30:00 | Market 09:30:00-16:00:00 | PostMarket 16:00:00-20:00:00")]
        [TestCase("2027-01-17", "")]
        [TestCase("2027-01-18", "Overnight 21:00:00-1.00:00:00")]
        [TestCase("2027-01-19", "Overnight 00:00:00-04:00:00 | PreMarket 04:00:00-09:30:00 | Market 09:30:00-16:00:00 | PostMarket 16:00:00-20:00:00 | Overnight 21:00:00-1.00:00:00")]
        public void UsEquityHours(DateTime date, string expected)
        {
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.USA, Symbols.SPY, SecurityType.Equity);

            var marketHours = hours.GetMarketHours(date);

            Assert.AreEqual(date.DayOfWeek, marketHours.DayOfWeek);
            Assert.AreEqual(expected, string.Join(" | ", marketHours.Segments.Select(x => $"{x.State} {x.Start}-{x.End}")));
        }

        [Test]
        public void UsEquityOvernightSessionIsExtendedMarketHours()
        {
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.USA, Symbols.SPY, SecurityType.Equity);
            var sundayOpen = new DateTime(2026, 12, 6, 21, 0, 0);

            Assert.IsFalse(hours.IsOpen(sundayOpen.AddMinutes(-1), extendedMarketHours: true));
            Assert.IsTrue(hours.IsOpen(sundayOpen, extendedMarketHours: true));
            Assert.IsFalse(hours.IsOpen(sundayOpen, extendedMarketHours: false));
            // the pause between 20:00 and 21:00
            Assert.IsTrue(hours.IsOpen(new DateTime(2026, 12, 7, 19, 59, 0), extendedMarketHours: true));
            Assert.IsFalse(hours.IsOpen(new DateTime(2026, 12, 7, 20, 0, 0), extendedMarketHours: true));
            Assert.IsFalse(hours.IsOpen(new DateTime(2026, 12, 7, 20, 59, 0), extendedMarketHours: true));
            Assert.IsTrue(hours.IsOpen(new DateTime(2026, 12, 7, 21, 0, 0), extendedMarketHours: true));

            // the Sunday is only open for extended market hours, like it is for futures
            Assert.IsFalse(hours.IsDateOpen(sundayOpen));
            Assert.IsTrue(hours.IsDateOpen(sundayOpen, extendedMarketHours: true));
            // the evening of a holiday holds the start of the next session
            Assert.IsFalse(hours.IsDateOpen(new DateTime(2027, 1, 18)));
            Assert.IsTrue(hours.IsDateOpen(new DateTime(2027, 1, 18), extendedMarketHours: true));
            Assert.IsFalse(hours.IsDateOpen(new DateTime(2026, 12, 25), extendedMarketHours: true));

            // the regular hours don't change
            Assert.AreEqual(TimeSpan.FromHours(6.5), hours.RegularMarketDuration);
            Assert.IsFalse(hours.IsMarketAlwaysOpen);
        }

        [Test]
        public void UsEquityTradingDays()
        {
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.USA, Symbols.SPY, SecurityType.Equity);

            // the Sunday evening is open but it's the start of Monday's session, so Monday is the trading day
            Assert.IsTrue(hours.IsDateOpen(new DateTime(2026, 12, 6), extendedMarketHours: true));
            Assert.IsFalse(hours.IsTradingDay(new DateTime(2026, 12, 6), extendedMarketHours: true));
            Assert.IsTrue(hours.IsTradingDay(new DateTime(2026, 12, 7)));
            Assert.IsTrue(hours.IsTradingDay(new DateTime(2026, 12, 7), extendedMarketHours: true));

            // the same for the evening of a holiday
            Assert.IsTrue(hours.IsDateOpen(new DateTime(2027, 1, 18), extendedMarketHours: true));
            Assert.IsFalse(hours.IsTradingDay(new DateTime(2027, 1, 18), extendedMarketHours: true));
            Assert.IsTrue(hours.IsTradingDay(new DateTime(2027, 1, 19)));

            // an early close day and the holiday after it
            Assert.IsTrue(hours.IsTradingDay(new DateTime(2026, 12, 24)));
            Assert.IsFalse(hours.IsTradingDay(new DateTime(2026, 12, 25), extendedMarketHours: true));
        }

        [Test]
        public void TradingDayCanHaveExtendedMarketHoursOnly()
        {
            // each day of the week is its own session for futures, and Sunday only has extended market hours
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.CME, Symbols.ES_Future_Chain, SecurityType.Future);
            var sunday = new DateTime(2025, 1, 5);

            Assert.IsFalse(hours.IsTradingDay(sunday));
            Assert.IsTrue(hours.IsTradingDay(sunday, extendedMarketHours: true));
            Assert.IsTrue(hours.IsTradingDay(sunday.AddDays(1)));
            Assert.IsFalse(hours.IsTradingDay(sunday.AddDays(-1), extendedMarketHours: true));
        }

        [Test]
        public void UsEquityNextMarketOpenAndClose()
        {
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.USA, Symbols.SPY, SecurityType.Equity);

            // before the change the week starts Monday at 04:00
            Assert.AreEqual(new DateTime(2026, 11, 30, 4, 0, 0), hours.GetNextMarketOpen(new DateTime(2026, 11, 27, 20, 0, 0), extendedMarketHours: true));
            // the first week of the change it starts Sunday at 21:00
            Assert.AreEqual(new DateTime(2026, 12, 6, 21, 0, 0), hours.GetNextMarketOpen(new DateTime(2026, 12, 4, 20, 0, 0), extendedMarketHours: true));
            Assert.AreEqual(new DateTime(2026, 12, 7, 9, 30, 0), hours.GetNextMarketOpen(new DateTime(2026, 12, 4, 20, 0, 0), extendedMarketHours: false));

            // a session is continuous from 21:00 to 20:00 the next day
            Assert.AreEqual(new DateTime(2026, 12, 7, 20, 0, 0), hours.GetNextMarketClose(new DateTime(2026, 12, 6, 21, 30, 0), extendedMarketHours: true));
            Assert.AreEqual(new DateTime(2026, 12, 7, 16, 0, 0), hours.GetNextMarketClose(new DateTime(2026, 12, 6, 21, 30, 0), extendedMarketHours: false));
            Assert.AreEqual(new DateTime(2026, 12, 7, 21, 0, 0), hours.GetNextMarketOpen(new DateTime(2026, 12, 7, 12, 0, 0), extendedMarketHours: true));
            Assert.AreEqual(new DateTime(2026, 12, 8, 9, 30, 0), hours.GetNextMarketOpen(new DateTime(2026, 12, 7, 12, 0, 0), extendedMarketHours: false));

            // around Christmas: Thursday's late session ends at 17:00 and the next open is Sunday at 21:00
            Assert.AreEqual(new DateTime(2026, 12, 24, 17, 0, 0), hours.GetNextMarketClose(new DateTime(2026, 12, 24, 12, 0, 0), extendedMarketHours: true));
            Assert.AreEqual(new DateTime(2026, 12, 24, 13, 0, 0), hours.GetNextMarketClose(new DateTime(2026, 12, 24, 12, 0, 0), extendedMarketHours: false));
            Assert.AreEqual(new DateTime(2026, 12, 27, 21, 0, 0), hours.GetNextMarketOpen(new DateTime(2026, 12, 24, 17, 0, 0), extendedMarketHours: true));
            Assert.AreEqual(new DateTime(2026, 12, 28, 9, 30, 0), hours.GetNextMarketOpen(new DateTime(2026, 12, 24, 17, 0, 0), extendedMarketHours: false));

            // Martin Luther King day: closed from Friday 20:00 until Monday 21:00
            Assert.AreEqual(new DateTime(2027, 1, 18, 21, 0, 0), hours.GetNextMarketOpen(new DateTime(2027, 1, 15, 20, 0, 0), extendedMarketHours: true));
            Assert.AreEqual(new DateTime(2027, 1, 19, 9, 30, 0), hours.GetNextMarketOpen(new DateTime(2027, 1, 15, 20, 0, 0), extendedMarketHours: false));
            Assert.AreEqual(new DateTime(2027, 1, 15), hours.GetPreviousTradingDay(new DateTime(2027, 1, 19)));
            Assert.AreEqual(new DateTime(2027, 1, 19), hours.GetNextTradingDay(new DateTime(2027, 1, 15)));
        }

        [Test]
        public void UsEquityCalendarDates()
        {
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.USA, Symbols.SPY, SecurityType.Equity);

            Assert.IsTrue(hours.Holidays.Contains(new DateTime(2026, 12, 25)));
            Assert.IsTrue(hours.Holidays.Contains(new DateTime(2027, 1, 18)));
            // an early close day is a kind of day in the calendar, the early close is the end of its regular hours
            Assert.AreEqual(TimeSpan.FromHours(13), hours.EarlyCloses[new DateTime(2026, 11, 27)]);
            Assert.AreEqual(TimeSpan.FromHours(13), hours.EarlyCloses[new DateTime(2026, 12, 24)]);
            Assert.IsEmpty(hours.LateOpens);
            // what takes no date is the current schedule
            Assert.AreEqual("Overnight 21:00:00-1.00:00:00", string.Join(" | ", hours.MarketHours[DayOfWeek.Sunday].Segments.Select(x => $"{x.State} {x.Start}-{x.End}")));
        }

        [TestCase("2025-01-05", "Sunday: PreMarket 18:00:00-1.00:00:00")]
        [TestCase("2025-01-06", "Monday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-17:00:00 | PreMarket 18:00:00-1.00:00:00")]
        [TestCase("2025-01-10", "Friday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-17:00:00")]
        [TestCase("2025-01-11", "Saturday: Closed")]
        // closed in the 'exchange' calendar, the 'product' one overrides it and says it's a regular date
        [TestCase("2024-12-31", "Tuesday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-17:00:00 | PreMarket 18:00:00-1.00:00:00")]
        [TestCase("2025-01-01", "Wednesday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-17:00:00 | PreMarket 18:00:00-1.00:00:00")]
        // a late open at 19:00 Chicago time the evening before, which is 20:00 in New York
        [TestCase("2025-03-02", "Sunday: PreMarket 20:00:00-1.00:00:00")]
        // Tuesday has its own session, 08:00 to 10:00 Chicago time, so its regular one doesn't start Monday evening
        [TestCase("2025-03-03", "Monday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-17:00:00")]
        [TestCase("2025-03-04", "Tuesday: Market 09:00:00-11:00:00 | PreMarket 18:00:00-1.00:00:00")]
        // Thursday is a 'half' day, Friday is closed in the 'exchange' calendar but closes at 12:00 Chicago time in the 'product' one
        [TestCase("2025-07-02", "Wednesday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-17:00:00 | PreMarket 18:00:00-1.00:00:00")]
        [TestCase("2025-07-03", "Thursday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-13:00:00 | PreMarket 18:00:00-1.00:00:00")]
        [TestCase("2025-07-04", "Friday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-13:00:00")]
        public void ReadsCalendarsAndSessions(DateTime date, string expected)
        {
            var hours = Load(SampleDatabase).GetExchangeHours(Market.CME, "AAA", SecurityType.Future);

            Assert.AreEqual(expected, ToString(hours.GetMarketHours(date)));
        }

        [Test]
        public void DateCanHaveASessionOnADayOfTheWeekWithoutHours()
        {
            // a Saturday that trades, 08:00 to 10:00 Chicago time, like a session added on a weekend
            var json = SampleDatabase.Replace(@"""dates"": [""2025-03-04""]", @"""dates"": [""2025-03-04"", ""2025-01-11""]", StringComparison.InvariantCulture);
            var hours = Load(json).GetExchangeHours(Market.CME, "AAA", SecurityType.Future);

            var saturday = new DateTime(2025, 1, 11);
            Assert.AreEqual("Saturday: Market 09:00:00-11:00:00", ToString(hours.GetMarketHours(saturday)));
            Assert.IsTrue(hours.IsTradingDay(saturday));
            Assert.IsTrue(hours.IsOpen(saturday.AddHours(10), extendedMarketHours: false));
            Assert.AreEqual(saturday.AddHours(9), hours.GetNextMarketOpen(saturday.AddDays(-1).AddHours(17), extendedMarketHours: false));

            // the rest of the Saturdays have no session
            Assert.AreEqual("Saturday: Closed", ToString(hours.GetMarketHours(saturday.AddDays(7))));
            Assert.IsFalse(hours.IsTradingDay(saturday.AddDays(7)));
        }

        [Test]
        public void ReadsCalendarDates()
        {
            var entry = Load(SampleDatabase).GetEntry(Market.CME, "AAA", SecurityType.Future);
            var hours = entry.ExchangeHours;

            Assert.AreEqual(TimeZones.Utc, entry.DataTimeZone);
            Assert.AreEqual(TimeZones.NewYork, hours.TimeZone);
            // the dates closed in the 'exchange' calendar are something else in the 'product' one, which overrides it
            Assert.IsEmpty(hours.Holidays);
            CollectionAssert.AreEquivalent(new[] { new DateTime(2025, 10, 13) }, hours.BankHolidays);
            CollectionAssert.AreEquivalent(new Dictionary<DateTime, TimeSpan>
            {
                { new DateTime(2025, 3, 4), TimeSpan.FromHours(11) },
                { new DateTime(2025, 7, 3), TimeSpan.FromHours(13) },
                { new DateTime(2025, 7, 4), TimeSpan.FromHours(13) }
            }, hours.EarlyCloses);
            CollectionAssert.AreEquivalent(new Dictionary<DateTime, TimeSpan> { { new DateTime(2025, 3, 3), TimeSpan.FromHours(-4) } }, hours.LateOpens);

            Assert.AreEqual(TimeSpan.FromHours(7.5), hours.RegularMarketDuration);
            Assert.AreEqual(new DateTime(2025, 1, 5, 18, 0, 0), hours.GetNextMarketOpen(new DateTime(2025, 1, 3, 17, 0, 0), extendedMarketHours: true));
            Assert.AreEqual(new DateTime(2025, 1, 6, 17, 0, 0), hours.GetNextMarketClose(new DateTime(2025, 1, 5, 18, 0, 0), extendedMarketHours: true));
        }

        [TestCase("2025-05-30", "Friday: Market 09:30:00-16:00:00")]
        [TestCase("2025-06-02", "Monday: Market 09:00:00-17:00:00")]
        // the new schedule has no session on Fridays
        [TestCase("2025-06-06", "Friday: Closed")]
        public void SchedulesApplyFromTheirStartDate(DateTime date, string expected)
        {
            var hours = Load(SampleDatabase).GetExchangeHours(Market.USA, "BBB", SecurityType.Equity);

            Assert.AreEqual(expected, ToString(hours.GetMarketHours(date)));
            // what takes no date is the current schedule
            Assert.AreEqual(TimeSpan.FromHours(8), hours.RegularMarketDuration);
            Assert.IsTrue(hours.MarketHours[DayOfWeek.Friday].IsClosedAllDay);
        }

        [Test]
        public void KindOfDayHasToBeDefinedByTheEntry()
        {
            var database = SampleDatabase.Replace(HalfSession, @"""other"": [", StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, database);

            var exception = Assert.Throws<FormatException>(() => Load(database));
            StringAssert.Contains("future-cme-aaa", exception.Message);
            StringAssert.Contains("2025-07-03 is a 'half' day", exception.Message);
        }

        [Test]
        public void KindOfDayDefinedTwiceInACalendarIsLoggedAndTheDatesOfBothAreUsed()
        {
            // a json object that defines a property twice keeps the last one, which would drop the first list of dates.
            // Names are not case sensitive, so these two are the same kind of day
            var duplicated = SampleDatabase.Replace(@"""closed"": [""2025-01-01"", ""2025-07-04""],", @"""closed"": [""2025-01-01""], ""CLOSED"": [""2025-07-04""],", StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, duplicated);

            var database = Load(SampleDatabase);
            MarketHoursDatabase result = null;
            var errors = GetErrorLogs(() => result = Load(duplicated));

            Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
            StringAssert.Contains("calendar 'exchange' defines the dates of 'CLOSED' more than once, the dates of all of them are used", errors[0]);
            AssertAreEqual(database, result, new DateTime(2024, 12, 1), new DateTime(2026, 2, 1));
        }

        // the 2nd of January is with the closed dates, which come first, and with the ones of the 'half' kind of day
        [TestCase(@"""closed"": [""2025-01-01"",", @"""closed"": [""2025-01-01"", ""2025-01-02"",",
            // it has no session of its own, what's left is the start of the one of Friday
            @"""half"": [""2025-07-03""]", @"""half"": [""2025-07-03"", ""20250102""]", "exchange", "Thursday: PreMarket 18:00:00-1.00:00:00")]
        // the 2nd of January is with the regular dates, which come first, and with the ones that close at 12:00
        [TestCase(@"""regular"": [""2025-01-01""]", @"""regular"": [""2025-01-01"", ""2025-01-02""]",
            @"""dates"": [""2025-07-04""]", @"""dates"": [""2025-07-04"", ""20250102""]", "product",
            "Thursday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-17:00:00 | PreMarket 18:00:00-1.00:00:00")]
        public void DateDefinedTwiceInACalendarIsLoggedAndTheFirstOneIsUsed(string first, string firstWithTheDate, string second, string secondWithTheDate,
            string calendar, string expected)
        {
            var duplicated = SampleDatabase.Replace(first, firstWithTheDate, StringComparison.InvariantCulture)
                .Replace(second, secondWithTheDate, StringComparison.InvariantCulture);
            StringAssert.Contains(firstWithTheDate, duplicated);
            StringAssert.Contains(secondWithTheDate, duplicated);

            MarketHoursDatabase result = null;
            var errors = GetErrorLogs(() => result = Load(duplicated));

            Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
            StringAssert.Contains($"calendar '{calendar}' defines 1 date(s) more than once and not the same way, like 20250102. What comes first is used", errors[0]);
            Assert.AreEqual(expected, ToString(result.GetExchangeHours(Market.CME, "AAA", SecurityType.Future).GetMarketHours(new DateTime(2025, 1, 2))));
        }

        [Test]
        public void DateDefinedTwiceTheSameWayInACalendarIsNotLogged()
        {
            var duplicated = SampleDatabase.Replace(@"""closed"": [""2025-01-01"", ""2025-07-04""],", @"""closed"": [""2025-01-01"", ""2025-07-04"", ""20250704""],", StringComparison.InvariantCulture)
                .Replace(@"{ ""close"": ""12:00:00"", ""dates"": [""2025-07-04""] }",
                    @"{ ""close"": ""12:00:00"", ""dates"": [""2025-07-04""] }, { ""close"": ""12:00:00"", ""dates"": [""2025-07-04""] }", StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, duplicated);

            var database = Load(SampleDatabase);
            MarketHoursDatabase result = null;
            var errors = GetErrorLogs(() => result = Load(duplicated));

            Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors));
            AssertAreEqual(database, result, new DateTime(2024, 12, 1), new DateTime(2026, 2, 1));
        }

        [TestCase(@"{ ""close"": ""12:00:00"", ""dates"": [""2025-07-04""] }", @"{ ""dates"": [""2025-07-04""] }")]
        [TestCase(@"{ ""close"": ""12:00:00"", ""dates"": [""2025-07-04""] }",
            @"{ ""close"": ""12:00:00"", ""session"": [ { ""start"": ""08:00:00"", ""end"": ""10:00:00"", ""state"": ""market"" } ], ""dates"": [""2025-07-04""] }")]
        public void HoursOfACalendarHaveAnOpenOrCloseTimeOrASession(string text, string invalid)
        {
            var database = SampleDatabase.Replace(text, invalid, StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, database);

            var exception = Assert.Throws<FormatException>(() => Load(database));
            StringAssert.Contains("calendar 'product'", exception.Message);
            StringAssert.Contains("the hours of 2025-07-04 are expected to have an 'open' and/or a 'close' time, or a 'session'", exception.Message);
        }

        [Test]
        public void DaysOfACalendarAreTheDatesOfEachKindOfDay()
        {
            // the other way round is not valid, the dates of a kind of day are written together
            var database = SampleDatabase.Replace(@"""closed"": [""2025-10-13""]", @"""2025-10-13"": ""closed""", StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, database);

            var exception = Assert.Throws<FormatException>(() => Load(database));
            StringAssert.Contains("calendar 'banks'", exception.Message);
            StringAssert.Contains("the dates of '2025-10-13' are expected as a list", exception.Message);
        }

        [Test]
        public void CalendarWithTimesRequiresTimeZone()
        {
            var database = SampleDatabase.Replace(@"""timeZone"": ""America/Chicago"",", string.Empty, StringComparison.InvariantCulture);

            var exception = Assert.Throws<FormatException>(() => Load(database));
            StringAssert.Contains("calendar 'product'", exception.Message);
        }

        [Test]
        public void CalendarHasToBeDefined()
        {
            var database = SampleDatabase.Replace(@"[""exchange"", ""product""]", @"[""exchange"", ""missing""]", StringComparison.InvariantCulture);

            var exception = Assert.Throws<FormatException>(() => Load(database));
            StringAssert.Contains("Calendar 'missing' is not defined", exception.Message);
        }

        [Test]
        public void LaterVersionIsNotSupported()
        {
            var database = SampleDatabase.Replace(@"{ ""2"": {", @"{ ""3"": {", StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, database);

            var exception = Assert.Throws<NotSupportedException>(() => Load(database));
            StringAssert.Contains("holds version 3 of its format, the supported version is 2", exception.Message);
        }

        // the file can hold the database in more than one version of the format, so a new one doesn't break the versions of Lean
        // that read this one
        [TestCase(@"{ ""3"": { ""markets"": [ { ""calendars"": null }, [ 1, 2 ] ], ""entries"": 5 }, ""2"": {", "} }")]
        [TestCase(@"{ ""2"": {", @"}, ""3"": { ""markets"": [ { ""calendars"": null }, [ 1, 2 ] ], ""entries"": 5 }, ""10"": [] }")]
        public void ReadsItsVersionAndSkipsTheOthers(string start, string end)
        {
            var versions = start + SampleDatabase.Substring(@"{ ""2"": {".Length, SampleDatabase.Length - @"{ ""2"": {".Length - "} }".Length) + end;
            Assert.AreNotEqual(SampleDatabase, versions);

            MarketHoursDatabase result = null;
            var errors = GetErrorLogs(() => result = Load(versions));

            Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors));
            AssertAreEqual(Load(SampleDatabase), result, new DateTime(2024, 12, 1), new DateTime(2026, 2, 1));
        }

        [Test]
        public void EntriesAreBuiltWhenTheyAreUsed()
        {
            // an entry that is not valid doesn't prevent using the rest of them
            var json = SampleDatabase.Replace(@"""dataTimeZone"": ""UTC""", @"""dataTimeZone"": ""America/Nowhere""", StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, json);

            var database = JsonConvert.DeserializeObject<MarketHoursDatabase>(json);

            Assert.AreEqual(2, database.ExchangeHoursListing.Count);
            Assert.IsTrue(database.ContainsKey(Market.CME, "AAA", SecurityType.Future));
            Assert.AreEqual(TimeZones.NewYork, database.GetExchangeHours(Market.USA, "BBB", SecurityType.Equity).TimeZone);
            for (var i = 0; i < 2; i++)
            {
                var exception = Assert.Throws<FormatException>(() => database.GetExchangeHours(Market.CME, "AAA", SecurityType.Future));
                StringAssert.Contains("Invalid market hours database entry 'future-cme-aaa'", exception.Message);
            }
        }

        [Test]
        public void FileIsNotUsedOnceItIsRead()
        {
            // entries are built when they are used, from what was read: the file can be replaced or deleted meanwhile
            var path = Path.GetTempFileName();
            MarketHoursDatabase database;
            try
            {
                File.WriteAllText(path, SampleDatabase);
                database = MarketHoursDatabase.FromFile(path);
                File.WriteAllText(path, "{ not a database");
            }
            finally
            {
                File.Delete(path);
            }
            Assert.IsFalse(File.Exists(path));

            AssertAreEqual(Load(SampleDatabase), database, new DateTime(2024, 12, 1), new DateTime(2026, 2, 1));
        }

        [Test]
        public void EntriesCanBeUsedForTheFirstTimeFromDifferentThreads()
        {
            var path = Path.Combine(Globals.GetDataFolderPath("market-hours"), MarketHoursDatabase.FileName);
            var expected = Build(MarketHoursDatabase.FromFile(path));

            // entries share their calendars, which keep what they converted last
            var database = MarketHoursDatabase.FromFile(path);
            System.Threading.Tasks.Parallel.ForEach(database.ExchangeHoursListing.Concat(database.ExchangeHoursListing),
                new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 16 }, entry => Assert.IsNotNull(entry.Value.ExchangeHours));

            AssertAreEqual(expected, database, new DateTime(2024, 1, 1), new DateTime(2028, 1, 1));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void EntryIsUpdatedWhetherItWasUsedOrNot(bool used)
        {
            var database = JsonConvert.DeserializeObject<MarketHoursDatabase>(SampleDatabase);
            var other = JsonConvert.DeserializeObject<MarketHoursDatabase>(SampleDatabase.Replace(@"""09:00:00"", ""end"": ""17:00:00""",
                @"""10:00:00"", ""end"": ""12:00:00""", StringComparison.InvariantCulture));
            var hours = used ? database.GetExchangeHours(Market.USA, "BBB", SecurityType.Equity) : null;
            if (used)
            {
                Assert.AreEqual("Monday: Market 09:00:00-17:00:00", ToString(hours.GetMarketHours(new DateTime(2025, 6, 2))));
            }

            database.Merge(other, resetCustomEntries: false);

            var result = database.GetExchangeHours(Market.USA, "BBB", SecurityType.Equity);
            Assert.AreEqual("Monday: Market 10:00:00-12:00:00", ToString(result.GetMarketHours(new DateTime(2025, 6, 2))));
            if (used)
            {
                // who holds the exchange hours sees the update
                Assert.AreSame(hours, result);
            }
            Assert.AreEqual("Friday: PreMarket 00:00:00-09:30:00 | Market 09:30:00-17:00:00",
                ToString(database.GetExchangeHours(Market.CME, "AAA", SecurityType.Future).GetMarketHours(new DateTime(2025, 1, 10))));
        }

        [TestCase(@"{ ""2"": {", @"{ ""version"": 2, ""2"": {", "the market hours database has the property 'version'")]
        [TestCase(@"""calendars"": {
    ""exchange""", @"""calendar"": { }, ""calendars"": {
    ""exchange""", "The market hours database has the property 'calendar'")]
        [TestCase(@"""banks"": {", @"""banks"": { ""timeZones"": ""UTC"",", "calendar 'banks' has the property 'timeZones'")]
        [TestCase(@"""regular"": [""2025-01-01""]
      },", @"""regular"": [""2025-01-01""]
      }, ""day"": { ""closed"": [""2025-07-03""] },", "calendar 'product' has the property 'day'")]
        [TestCase(@"{ ""close"": ""12:00:00"",", @"{ ""close"": ""12:00:00"", ""opn"": ""08:00:00"",", "calendar 'product', in the hours of 2025-07-04, has the property 'opn'")]
        [TestCase(@"{ ""close"": ""12:00:00"", ""dates"": [""2025-07-04""] }", @"{ ""close"": ""12:00:00"", ""date"": [""2025-07-04""] }", "calendar 'product', in its hours number 3, has the property 'date'")]
        [TestCase(@"""bankHolidays"": [""banks""],", @"""bankHolidays"": [""banks""], ""calender"": [""exchange""],", "entry 'future-cme-aaa' has the property 'calender'")]
        // a session that is not the one of a day of the week is the one of a kind of day, and no calendar has such a kind of day
        [TestCase(@"""monday-thursday"": [", @"""mondya-thursday"": [", "schedule 'equity' defines the session 'mondya-thursday'")]
        [TestCase(HalfSession, @"""half"": [ ], ""quarter"": [", "schedule 'future' defines the session 'quarter'")]
        public void WhatLooksLikeATypoIsLogged(string text, string typo, string expectedError)
        {
            var database = SampleDatabase.Replace(text, typo, StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, database);

            var errors = GetErrorLogs(() => Load(database));

            Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
            StringAssert.Contains(expectedError, errors[0]);
            StringAssert.Contains(expectedError.Contains("session", StringComparison.InvariantCulture) ? "never used" : "is not known and is ignored", errors[0]);
        }

        [TestCase("2027-12-25", "2027-09-26", 45, null)]
        [TestCase("2027-12-25", "2027-11-09", 45, null)]
        [TestCase("2027-12-25", "2027-11-10 00:00", 45, null)]
        // from 45 days before the last date
        [TestCase("2027-12-25", "2027-11-11", 45, "has no dates after 2027-12-25")]
        [TestCase("2027-12-25", "2027-12-25 18:00", 45, "has no dates after 2027-12-25")]
        [TestCase("2027-12-25", "2028-01-04", 45, "has no dates after 2027-12-25")]
        // a calendar can ask for another notice
        [TestCase("2027-12-25", "2027-12-05 23:59", 20, null)]
        [TestCase("2027-12-25", "2027-12-06", 20, "has no dates after 2027-12-25")]
        // a negative one is after the last date: the dates of a market that only closes around the new year are published shortly before
        [TestCase("2027-01-01", "2026-12-04", -303, null)]
        [TestCase("2027-01-01", "2027-01-02", -303, null)]
        [TestCase("2027-01-01", "2027-10-31 23:59", -303, null)]
        [TestCase("2027-01-01", "2027-11-01", -303, "has no dates after 2027-01-01")]
        [TestCase("2027-01-01", "2028-02-01", -303, "has no dates after 2027-01-01")]
        public void CalendarsThatEndAreAnError(DateTime lastDate, DateTime utcNow, int noticeDays, string expected)
        {
            Assert.AreEqual(45, MarketHoursDatabaseJson.CalendarsEndNotice.TotalDays);
            var error = MarketHoursDatabaseJson.GetCalendarEndError("equity-usa", lastDate, utcNow, TimeSpan.FromDays(noticeDays));

            if (expected == null)
            {
                Assert.IsNull(error);
            }
            else
            {
                StringAssert.Contains($"calendar 'equity-usa' {expected}, please update market-hours.json", error);
            }
        }

        [Test]
        public void CalendarsThatEndAreLoggedWhenTheEntryIsUsed()
        {
            // the calendars of the future end in 2025, the equity uses none
            var database = JsonConvert.DeserializeObject<MarketHoursDatabase>(SampleDatabase);

            var errors = GetErrorLogs(() => database.GetExchangeHours(Market.USA, "BBB", SecurityType.Equity), calendarsEnd: true);
            Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors));

            errors = GetErrorLogs(() =>
            {
                database.GetExchangeHours(Market.CME, "AAA", SecurityType.Future);
                database.GetExchangeHours(Market.CME, "AAA", SecurityType.Future);
            }, calendarsEnd: true);
            Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
            // the calendar that holds the last date of the ones the entry uses is the one that ends, the first one if many do
            StringAssert.Contains("calendar 'exchange' has no dates after 2025-07-04, please update market-hours.json", errors[0]);
        }

        [Test]
        public void CalendarThatEndsIsLoggedOnceEachTimeTheDatabaseIsLoaded()
        {
            // two entries that share their calendars, which end in 2025
            var json = JsonConvert.DeserializeObject<JObject>(SampleDatabase, new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
            var futures = (JArray)json[MarketHoursDatabaseJson.FormatVersion.ToStringInvariant()]["entries"]["future"];
            var other = (JObject)futures[0].DeepClone();
            other["tickers"] = new JArray("ccc");
            other["dataTimeZone"] = "America/Chicago";
            futures.Add(other);
            var text = json.ToString();

            var errors = GetErrorLogs(() =>
            {
                var database = JsonConvert.DeserializeObject<MarketHoursDatabase>(text);
                Assert.AreEqual(TimeZones.Utc, database.GetEntry(Market.CME, "AAA", SecurityType.Future).DataTimeZone);
                Assert.AreEqual(TimeZones.Chicago, database.GetEntry(Market.CME, "CCC", SecurityType.Future).DataTimeZone);

            }, calendarsEnd: true);

            Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
            StringAssert.Contains("calendar 'exchange' has no dates after 2025-07-04", errors[0]);

            // live trading loads the database again every day, and it's logged again although it's the last error that was logged
            errors = GetErrorLogs(() =>
            {
                var database = JsonConvert.DeserializeObject<MarketHoursDatabase>(text);
                Assert.AreEqual(TimeZones.Chicago, database.GetEntry(Market.CME, "CCC", SecurityType.Future).DataTimeZone);
                Assert.AreEqual(TimeZones.Utc, database.GetEntry(Market.CME, "AAA", SecurityType.Future).DataTimeZone);
            }, calendarsEnd: true);

            Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
            StringAssert.Contains("calendar 'exchange' has no dates after 2025-07-04", errors[0]);
        }

        [TestCase("[*]")]
        [TestCase("*")]
        [TestCase(" * ")]
        public void WildcardTickerIsReadWithAndWithoutBrackets(string wildcard)
        {
            // both stand for every ticker of the market without an entry of its own
            var equity = EquityEntry.Replace(@"""bbb""", $@"""{wildcard}"", ""ddd""", StringComparison.InvariantCulture);
            Assert.AreNotEqual(EquityEntry, equity);
            var database = Load(ReplaceLast(SampleDatabase, EquityEntry, equity));

            var key = new SecurityDatabaseKey(Market.USA, null, SecurityType.Equity);
            Assert.AreEqual(SecurityDatabaseKey.Wildcard, key.Symbol);
            CollectionAssert.Contains(database.ExchangeHoursListing.Select(x => x.Key).ToList(), key);

            var expected = ToString(database.GetExchangeHours(Market.USA, "DDD", SecurityType.Equity).GetMarketHours(new DateTime(2025, 6, 6)));
            Assert.AreEqual(expected, ToString(database.GetExchangeHours(Market.USA, "ANY", SecurityType.Equity).GetMarketHours(new DateTime(2025, 6, 6))));
            Assert.AreEqual(expected, ToString(database.GetExchangeHours(Market.USA, Symbols.SPY, SecurityType.Equity).GetMarketHours(new DateTime(2025, 6, 6))));

            // and it's written without them
            var json = ParseJson(JsonConvert.SerializeObject(database));
            CollectionAssert.AreEquivalent(new[] { "*", "ddd" }, GetEntries(json).Single(x => x["market"].Value<string>() == "usa")["tickers"].Values<string>());
        }

        [Test]
        public void WildcardTickerWrittenBothWaysIsDefinedTwice()
        {
            var equity = EquityEntry.Replace(@"""bbb""", @"""*"", ""[*]""", StringComparison.InvariantCulture);
            var errors = GetErrorLogs(() => Load(ReplaceLast(SampleDatabase, EquityEntry, equity)).GetExchangeHours(Market.USA, "ANY", SecurityType.Equity));

            Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
            StringAssert.Contains("entry 'equity-usa-[*]' is defined more than once, the first one is used", errors[0]);
        }

        [Test]
        public void CalendarCanSayItsEndIsNotLogged()
        {
            // the dates of the 'product' calendar are not known ahead of time, like the ones a market closed because of an outage,
            // so the one that ends is the 'exchange' calendar although the other one holds a later date
            var later = SampleDatabase.Replace(@"""dates"": [""2025-03-04""]", @"""dates"": [""2025-03-04"", ""2025-09-01""]", StringComparison.InvariantCulture);
            var withWarning = later.Replace(@"""overrideLevel"": 1,", @"""overrideLevel"": 1, ""noticeDays"": 45,", StringComparison.InvariantCulture);
            var withoutWarning = later.Replace(@"""overrideLevel"": 1,", @"""overrideLevel"": 1, ""noticeDays"": 0,", StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, later);
            Assert.AreNotEqual(later, withoutWarning);

            // it's logged unless the calendar says otherwise
            SecurityExchangeHours expected = null;
            foreach (var json in new[] { later, withWarning })
            {
                var logged = GetErrorLogs(() => expected = JsonConvert.DeserializeObject<MarketHoursDatabase>(json)
                    .GetExchangeHours(Market.CME, "AAA", SecurityType.Future), calendarsEnd: true);
                Assert.AreEqual(1, logged.Count, string.Join(Environment.NewLine, logged));
                StringAssert.Contains("calendar 'product' has no dates after 2025-09-01", logged[0]);
            }

            SecurityExchangeHours hours = null;
            var errors = GetErrorLogs(() => hours = JsonConvert.DeserializeObject<MarketHoursDatabase>(withoutWarning)
                .GetExchangeHours(Market.CME, "AAA", SecurityType.Future), calendarsEnd: true);
            Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
            StringAssert.Contains("calendar 'exchange' has no dates after 2025-07-04", errors[0]);

            // its dates are used like the ones of any other calendar
            foreach (var date in new[] { new DateTime(2025, 3, 3), new DateTime(2025, 3, 4), new DateTime(2025, 7, 4), new DateTime(2025, 9, 1) })
            {
                Assert.AreEqual(ToString(expected.GetMarketHours(date)), ToString(hours.GetMarketHours(date)));
            }
            Assert.AreEqual("Monday: Market 09:00:00-11:00:00 | PreMarket 18:00:00-1.00:00:00", ToString(hours.GetMarketHours(new DateTime(2025, 9, 1))));

            // an entry that only uses calendars like that has none that ends
            var only = withoutWarning.Replace(@"""calendars"": [""exchange"", ""product""],", @"""calendars"": [""product""],", StringComparison.InvariantCulture);
            Assert.AreNotEqual(withoutWarning, only);
            errors = GetErrorLogs(() => JsonConvert.DeserializeObject<MarketHoursDatabase>(only)
                .GetExchangeHours(Market.CME, "AAA", SecurityType.Future), calendarsEnd: true);
            Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors));
        }

        // the 'product' calendar ended on 2025-09-01. A negative notice is that many days after its last date
        [TestCase(45, true)]
        [TestCase(20, true)]
        [TestCase(-30, true)]
        [TestCase(-100000, false)]
        public void CalendarCanAskForItsOwnNotice(int noticeDays, bool expectedError)
        {
            var later = SampleDatabase.Replace(@"""dates"": [""2025-03-04""]", @"""dates"": [""2025-03-04"", ""2025-09-01""]", StringComparison.InvariantCulture);
            var json = later.Replace(@"""overrideLevel"": 1,", $@"""overrideLevel"": 1, ""noticeDays"": {noticeDays},", StringComparison.InvariantCulture);
            Assert.AreNotEqual(later, json);

            var errors = GetErrorLogs(() => JsonConvert.DeserializeObject<MarketHoursDatabase>(json)
                .GetExchangeHours(Market.CME, "AAA", SecurityType.Future), calendarsEnd: true);

            if (expectedError)
            {
                Assert.AreEqual(1, errors.Count, string.Join(Environment.NewLine, errors));
                StringAssert.Contains("calendar 'product' has no dates after 2025-09-01", errors[0]);
            }
            else
            {
                // it's the calendar with the last date, so it's the one that says when the calendars of the entry end
                Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors));
            }
        }

        [TestCase("true", 0)]
        [TestCase("false", 1)]
        public void CalendarsThatEndAreNotLoggedForADelistedEntry(string delisted, int expectedErrors)
        {
            // the calendars of the future end in 2025. Its tickers no longer trade and the entry is kept for their history
            var json = SampleDatabase.Replace(@"""tickers"": [""aaa""],", $@"""tickers"": [""aaa""], ""delisted"": {delisted},", StringComparison.InvariantCulture);
            Assert.AreNotEqual(SampleDatabase, json);
            var database = JsonConvert.DeserializeObject<MarketHoursDatabase>(json);

            SecurityExchangeHours hours = null;
            var errors = GetErrorLogs(() => hours = database.GetExchangeHours(Market.CME, "AAA", SecurityType.Future), calendarsEnd: true);
            Assert.AreEqual(expectedErrors, errors.Count, string.Join(Environment.NewLine, errors));
            if (expectedErrors > 0)
            {
                StringAssert.Contains("calendar 'exchange' has no dates after 2025-07-04", errors[0]);
            }

            // it has the hours it had
            var expected = Load(SampleDatabase).GetExchangeHours(Market.CME, "AAA", SecurityType.Future);
            foreach (var date in new[] { new DateTime(2025, 7, 3), new DateTime(2025, 7, 4), new DateTime(2025, 7, 7) })
            {
                Assert.AreEqual(ToString(expected.GetMarketHours(date)), ToString(hours.GetMarketHours(date)));
            }
            CollectionAssert.AreEquivalent(expected.Holidays, hours.Holidays);
        }

        [Test]
        public void DataFolderDelistedEntriesDoNotLogThatTheirCalendarsEnd()
        {
            // FXCM is no longer used: its entries are kept for their history, and the calendars of most of them ended years ago
            var path = Path.Combine(Globals.GetDataFolderPath("market-hours"), MarketHoursDatabase.FileName);
            var json = GetEntries(ParseJson(File.ReadAllText(path))).Where(entry => entry["market"].Value<string>() == Market.FXCM).ToList();
            Assert.IsNotEmpty(json);
            Assert.IsTrue(json.All(entry => entry["delisted"]?.Value<bool>() == true));

            var entries = MarketHoursDatabase.FromFile(path).ExchangeHoursListing.Where(kvp => kvp.Key.Market == Market.FXCM).ToList();
            Assert.GreaterOrEqual(entries.Count, json.Count);
            var errors = GetErrorLogs(() => entries.ForEach(kvp => _ = kvp.Value.ExchangeHours), calendarsEnd: true);
            Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors));
        }

        [Test]
        public void SessionCanEndAfterItsDate()
        {
            // an evening session that belongs to the date it starts on and ends at 03:00 the next day
            var schedule = new MarketHoursSchedule(DateTime.MinValue, new Dictionary<DayOfWeek, IEnumerable<MarketHoursSegment>>
            {
                {
                    DayOfWeek.Monday, new[]
                    {
                        new MarketHoursSegment(MarketHoursState.Market, TimeSpan.FromHours(9), TimeSpan.FromHours(16)),
                        new MarketHoursSegment(MarketHoursState.PostMarket, TimeSpan.FromHours(17), TimeSpan.FromHours(27))
                    }
                }
            });
            var monday = new DateTime(2025, 1, 6);
            var hours = new SecurityExchangeHours(TimeZones.HongKong, new[] { schedule },
                new Dictionary<DateTime, MarketHoursDateOverride> { { monday.AddDays(7), MarketHoursDateOverride.Closed } });

            Assert.AreEqual("Monday: Market 09:00:00-16:00:00 | PostMarket 17:00:00-1.00:00:00", ToString(hours.GetMarketHours(monday)));
            Assert.AreEqual("Tuesday: PostMarket 00:00:00-03:00:00", ToString(hours.GetMarketHours(monday.AddDays(1))));
            Assert.AreEqual(monday.AddDays(1).AddHours(3), hours.GetNextMarketClose(monday.AddHours(18), extendedMarketHours: true));

            // the session of the closed date doesn't exist, including its part of the next day
            Assert.AreEqual("Monday: Closed", ToString(hours.GetMarketHours(monday.AddDays(7))));
            Assert.AreEqual("Tuesday: Closed", ToString(hours.GetMarketHours(monday.AddDays(8))));
        }

        [Test]
        public void SessionSegmentsHaveToBeSorted()
        {
            Assert.Throws<ArgumentException>(() => new MarketHoursSchedule(DateTime.MinValue, new Dictionary<DayOfWeek, IEnumerable<MarketHoursSegment>>
            {
                {
                    DayOfWeek.Monday, new[]
                    {
                        new MarketHoursSegment(MarketHoursState.Market, TimeSpan.FromHours(9), TimeSpan.FromHours(16)),
                        new MarketHoursSegment(MarketHoursState.PostMarket, TimeSpan.FromHours(15), TimeSpan.FromHours(20))
                    }
                }
            }));
        }

        /// <summary>
        /// Reads the database and builds all its entries: they are built the first time they are used, and that's when what is
        /// wrong in them is known
        /// </summary>
        private static MarketHoursDatabase Load(string json)
        {
            return Build(JsonConvert.DeserializeObject<MarketHoursDatabase>(json));
        }

        private static MarketHoursDatabase Build(MarketHoursDatabase database)
        {
            foreach (var entry in database.ExchangeHoursListing)
            {
                Assert.IsNotNull(entry.Value.ExchangeHours);
            }
            return database;
        }

        /// <summary>
        /// Gets the errors the action logs. The ones about calendars that end depend on the date the test runs, so they are left out
        /// unless asked for
        /// </summary>
        private static List<string> GetErrorLogs(Action action, bool calendarsEnd = false)
        {
            var handler = new QueueLogHandler();
            var previous = Log.LogHandler;
            Log.LogHandler = handler;
            try
            {
                action();
            }
            finally
            {
                Log.LogHandler = previous;
            }
            return handler.Logs.Where(x => x.MessageType == LogType.Error).Select(x => x.Message)
                .Where(x => calendarsEnd || !x.Contains("' has no dates after ", StringComparison.InvariantCulture)).ToList();
        }

        /// <summary>
        /// Gets every name of the database: the ones of its calendars, schedules and entries, the ones entries use to name them,
        /// the kinds of day of its calendars and the sessions and states of its schedules
        /// </summary>
        private static List<string> GetNames(JObject json)
        {
            var calendars = json["calendars"].Children<JProperty>().ToList();
            var schedules = json["schedules"].Children<JProperty>().ToList();
            var entries = GetEntries(json);
            var sessions = schedules.SelectMany(schedule => schedule.Value.SelectMany(x => ((JObject)x).Properties())).ToList();

            return calendars.Select(x => x.Name)
                .Concat(calendars.SelectMany(calendar => (calendar.Value["days"] ?? new JObject()).Children<JProperty>().Select(kind => kind.Name)))
                .Concat(schedules.Select(x => x.Name))
                .Concat(sessions.Select(x => x.Name))
                .Concat(sessions.Where(x => x.Value.Type == JTokenType.Array).SelectMany(x => x.Value.Select(segment => segment["state"].Value<string>())))
                .Concat(json["entries"].Children<JProperty>().Select(x => x.Name))
                .Concat(entries.Select(entry => entry["market"].Value<string>()))
                .Concat(entries.SelectMany(entry => entry["tickers"].Values<string>()))
                .Concat(entries.SelectMany(entry => (entry["calendars"] ?? new JArray()).Concat(entry["bankHolidays"] ?? new JArray()).Select(x => x.Value<string>())))
                .Concat(entries.Select(entry => entry["schedule"].Value<string>()))
                .ToList();
        }

        private static string ReplaceFirst(string text, string oldValue, string newValue)
        {
            var index = text.IndexOf(oldValue, StringComparison.InvariantCulture);
            Assert.GreaterOrEqual(index, 0);
            return text.Substring(0, index) + newValue + text.Substring(index + oldValue.Length);
        }

        private static string ReplaceLast(string text, string oldValue, string newValue)
        {
            var index = text.LastIndexOf(oldValue, StringComparison.InvariantCulture);
            Assert.GreaterOrEqual(index, 0);
            return text.Substring(0, index) + newValue + text.Substring(index + oldValue.Length);
        }

        /// <summary>
        /// Gets the entries of the database of the given json, the ones of every security type
        /// </summary>
        private static List<JObject> GetEntries(JObject json)
        {
            return json["entries"].Children<JProperty>().SelectMany(securityType => securityType.Value.Cast<JObject>()).ToList();
        }

        /// <summary>
        /// Gets the entry of a ticker in the database of the given json
        /// </summary>
        private static JObject GetEntry(JObject json, string securityType, string market, string ticker)
        {
            return json["entries"][securityType].Cast<JObject>()
                .Single(entry => entry["market"].Value<string>() == market && entry["tickers"].Values<string>().Contains(ticker));
        }

        /// <summary>
        /// Parses the database of the given json, which is under the version of its format
        /// </summary>
        private static JObject ParseJson(string json)
        {
            return (JObject)ParseRoot(json)["2"];
        }

        private static JObject ParseRoot(string json)
        {
            // we want the dates as they are written
            return JsonConvert.DeserializeObject<JObject>(json, new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
        }

        private static void AssertAreEqual(MarketHoursDatabase expectedDatabase, MarketHoursDatabase actualDatabase, DateTime start, DateTime end,
            bool ignoreCase = false)
        {
            string GetName(string name) => ignoreCase ? name?.ToLowerInvariant() : name;

            var expectedListing = expectedDatabase.ExchangeHoursListing.ToDictionary();
            var actualListing = actualDatabase.ExchangeHoursListing.ToDictionary();
            CollectionAssert.AreEquivalent(expectedListing.Keys.Select(key => GetName(key.ToString())), actualListing.Keys.Select(key => GetName(key.ToString())));

            var differences = new List<string>();
            foreach (var kvp in expectedListing)
            {
                var name = kvp.Key.ToString();
                var expected = kvp.Value.ExchangeHours;
                var actual = actualListing[kvp.Key].ExchangeHours;
                Assert.AreEqual(kvp.Value.DataTimeZone, actualListing[kvp.Key].DataTimeZone, name);
                Assert.AreEqual(expected.TimeZone, actual.TimeZone, name);

                CollectionAssert.AreEqual(expected.Schedules.Select(x => x.StartDate), actual.Schedules.Select(x => x.StartDate), $"{name} schedules");
                CollectionAssert.AreEqual(expected.Schedules.Select(x => GetName(string.Join(",", x.SessionNames))),
                    actual.Schedules.Select(x => GetName(string.Join(",", x.SessionNames))), $"{name} kinds of day");

                var holidays = expected.Holidays;
                CollectionAssert.AreEquivalent(holidays, actual.Holidays, $"{name} holidays");
                CollectionAssert.AreEquivalent(expected.BankHolidays, actual.BankHolidays, $"{name} bank holidays");
                // an early close or late open on a holiday does nothing, so it's not written
                CollectionAssert.AreEquivalent(expected.EarlyCloses.Where(x => !holidays.Contains(x.Key)), actual.EarlyCloses, $"{name} early closes");
                CollectionAssert.AreEquivalent(expected.LateOpens.Where(x => !holidays.Contains(x.Key)), actual.LateOpens, $"{name} late opens");
                CollectionAssert.AreEquivalent(
                    expected.GetDateOverrides().Select(x => $"{x.Key:yyyy-MM-dd} {GetName(x.Value.SessionName)}"),
                    actual.GetDateOverrides().Select(x => $"{x.Key:yyyy-MM-dd} {GetName(x.Value.SessionName)}"), $"{name} date overrides");

                for (var date = start; date <= end && differences.Count < 20; date = date.AddDays(1))
                {
                    var expectedHours = ToString(expected.GetMarketHours(date));
                    var actualHours = ToString(actual.GetMarketHours(date));
                    if (expectedHours != actualHours)
                    {
                        differences.Add($"{name} {date:yyyy-MM-dd} expected [{expectedHours}] but was [{actualHours}]");
                    }
                }
            }

            Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
        }

        private static string ToString(LocalMarketHours marketHours)
        {
            return marketHours.IsClosedAllDay
                ? $"{marketHours.DayOfWeek}: Closed"
                : $"{marketHours.DayOfWeek}: " + string.Join(" | ", marketHours.Segments.Select(x => $"{x.State} {x.Start}-{x.End}"));
        }
    }
}
