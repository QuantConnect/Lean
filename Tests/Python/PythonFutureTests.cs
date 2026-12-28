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
using System.Linq;
using NUnit.Framework;
using Python.Runtime;
using QuantConnect.Algorithm;
using QuantConnect.Data.UniverseSelection;
using QuantConnect.Securities;
using QuantConnect.Securities.Future;
using QuantConnect.Tests.Engine.DataFeeds;

namespace QuantConnect.Tests.Python
{
    [TestFixture]
    public class PythonFutureTests
    {
        private static readonly DateTime _localTime = new(2013, 10, 7);

        // Two contracts expire within 182 days, the third one doesn't
        private static readonly Symbol[] _contracts = new[]
        {
            Symbol.CreateFuture(Futures.Indices.SP500EMini, Market.CME, new DateTime(2013, 12, 20)),
            Symbol.CreateFuture(Futures.Indices.SP500EMini, Market.CME, new DateTime(2014, 3, 21)),
            Symbol.CreateFuture(Futures.Indices.SP500EMini, Market.CME, new DateTime(2014, 6, 20))
        };

        [TestCase("lambda universe: universe.expiration(0, 182)", 2)]
        [TestCase("lambda universe, days=182: universe.expiration(0, days)", 2)]
        [TestCase("filter_in_place", 2)]
        [TestCase("lambda universe: None", 3)]
        [TestCase("lambda universe: []", 0)]
        [TestCase("lambda universe: [x.symbol for x in universe][:1]", 1)]
        // The second symbol is not in the chain
        [TestCase("lambda universe: [list(universe)[0].symbol, Symbol.create_future('ES', 'cme', datetime(2020, 3, 20))]", 1)]
        public void PythonFilterSelectsContracts(string filter, int expectedCount)
        {
            var future = AddFutureWithPythonFilter(filter);

            CollectionAssert.AreEqual(_contracts.Take(expectedCount), Filter(future));
        }

        [Test]
        public void PythonFilterWithInvalidResultThrows()
        {
            var future = AddFutureWithPythonFilter("lambda universe: 1");

            Assert.Throws<ArgumentException>(() => Filter(future));
        }

        [Test]
        public void FilterReturningNullKeepsInPlaceChanges()
        {
            var future = AddFuture();
            future.SetFilter(universe =>
            {
                universe.Expiration(0, 182);
                return null;
            });

            CollectionAssert.AreEqual(_contracts.Take(2), Filter(future));
        }

        private static Future AddFutureWithPythonFilter(string filter)
        {
            var future = AddFuture();
            using (Py.GIL())
            {
                var module = PyModule.FromString(Guid.NewGuid().ToString(),
                    "from AlgorithmImports import *\n" +
                    "def filter_in_place(universe):\n" +
                    "    universe.expiration(0, 182)\n" +
                    $"selected_filter = {filter}\n");
                future.SetFilter(module.GetAttr("selected_filter"));
            }
            return future;
        }

        private static Future AddFuture()
        {
            var algorithm = new QCAlgorithm();
            algorithm.SubscriptionManager.SetDataManager(new DataManagerStub(algorithm));
            return algorithm.AddFuture(Futures.Indices.SP500EMini);
        }

        private static Symbol[] Filter(Future future)
        {
            var data = _contracts.Select(symbol => new FutureUniverse { Symbol = symbol }).ToList();
            return future.ContractFilter.Filter(new FutureFilterUniverse(data, _localTime)).Select(x => x.Symbol).ToArray();
        }
    }
}
