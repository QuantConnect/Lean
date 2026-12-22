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

using System.Collections.Generic;
using System.Linq;
using QuantConnect.Data.UniverseSelection;
using QuantConnect.Securities;

namespace QuantConnect.Lean.Engine.DataFeeds
{
    /// <summary>
    /// Helper class used to managed pending security removals <see cref="UniverseSelection"/>
    /// </summary>
    public class PendingRemovalsManager
    {
        private readonly Dictionary<Universe, List<Universe.Member>> _pendingRemovals;
        private readonly List<Security> _pendingDelistedRemovals = new();
        private readonly IOrderProvider _orderProvider;

        /// <summary>
        /// Current pending removals
        /// </summary>
        public IReadOnlyDictionary<Universe, List<Universe.Member>> PendingRemovals => _pendingRemovals;

        /// <summary>
        /// Create a new instance
        /// </summary>
        /// <param name="orderProvider">The order provider used to determine if it is safe to remove a security</param>
        public PendingRemovalsManager(IOrderProvider orderProvider)
        {
            _orderProvider = orderProvider;
            _pendingRemovals = new Dictionary<Universe, List<Universe.Member>>();
        }

        /// <summary>
        /// Determines if we can safely remove the security member from a universe.
        /// We must ensure that we have zero holdings, no open orders, and no existing portfolio targets
        /// </summary>
        private bool IsSafeToRemove(Universe.Member member, Universe universe)
        {
            var security = member.Security;
            if (!IsSafeToRemove(security))
            {
                return false;
            }

            // don't remove if any member in the universe which uses this 'member' as underlying can't be removed
            // covers the options use case
            return !universe.Securities.Any(pair => pair.Key.Underlying == security.Symbol && !IsSafeToRemove(pair.Value, universe));
        }

        /// <summary>
        /// Determines if we can safely remove the security from the algorithm.
        /// We must ensure that we have zero holdings, no open orders, no existing portfolio targets and no unsettled funds
        /// </summary>
        private bool IsSafeToRemove(Security security)
        {
            // but don't physically remove it from the algorithm if we hold stock or have open orders against it or an open target
            var openOrders = _orderProvider.GetOpenOrders(x => x.Symbol == security.Symbol);
            if (security.HoldStock || openOrders.Any() || security.Holdings.Target != null && security.Holdings.Target.Quantity != 0)
            {
                return false;
            }

            // don't remove if there are unsettled positions
            var unsettledCash = security.SettlementModel.GetUnsettledCash();
            return unsettledCash == default || unsettledCash.Amount <= 0;
        }

        /// <summary>
        /// Will determine if the <see cref="Security"/> can be removed.
        /// If it can be removed will add it to <see cref="PendingRemovals"/>
        /// </summary>
        /// <param name="member">The security to remove</param>
        /// <param name="universe">The universe which the security is a member of</param>
        /// <returns>The member to remove</returns>
        public List<RemovedMember> TryRemoveMember(Universe.Member member, Universe universe)
        {
            if (IsSafeToRemove(member, universe))
            {
                return new List<RemovedMember> {new RemovedMember(universe, member.Security)};
            }

            if (_pendingRemovals.ContainsKey(universe))
            {
                if (!_pendingRemovals[universe].Contains(member))
                {
                    _pendingRemovals[universe].Add(member);
                }
            }
            else
            {
                _pendingRemovals.Add(universe, new List<Universe.Member> { member });
            }

            return null;
        }

        /// <summary>
        /// Will determine if the delisted <see cref="Security"/> can be removed from the algorithm.
        /// If it can't be removed yet, like before its delisting liquidation or while its funds settle,
        /// it's kept as a pending removal, see <see cref="CheckPendingDelistedRemovals"/>
        /// </summary>
        /// <param name="security">The delisted security to remove</param>
        /// <returns>True if the security can be removed</returns>
        public bool TryRemoveDelisted(Security security)
        {
            if (IsSafeToRemove(security))
            {
                return true;
            }

            if (!_pendingDelistedRemovals.Contains(security))
            {
                _pendingDelistedRemovals.Add(security);
            }
            return false;
        }

        /// <summary>
        /// Will check the pending removals of delisted securities, see <see cref="TryRemoveDelisted"/>
        /// </summary>
        /// <returns>The delisted securities which can now be removed, null if none</returns>
        public List<Security> CheckPendingDelistedRemovals()
        {
            List<Security> result = null;
            for (var i = _pendingDelistedRemovals.Count - 1; i >= 0; i--)
            {
                var security = _pendingDelistedRemovals[i];
                if (IsSafeToRemove(security))
                {
                    _pendingDelistedRemovals.RemoveAt(i);
                    (result ??= new()).Add(security);
                }
            }
            return result;
        }

        /// <summary>
        /// Will check if the security is pending for removal
        /// </summary>
        /// <param name="security">The security</param>
        /// <param name="isInternal">Whether it's an internal subscription</param>
        /// <returns>Whether the security is pending for removal</returns>
        public bool IsPendingForRemoval(Security security, bool isInternal)
        {
            return _pendingRemovals.Values.Any(x => x.Any(y => y.IsInternal == isInternal && y.Security.Symbol == security.Symbol));
        }

        /// <summary>
        /// Will check if the member is pending for removal
        /// </summary>
        /// <param name="member">The universe member</param>
        /// <returns>Whether the security is pending for removal</returns>
        public bool IsPendingForRemoval(Universe.Member member)
        {
            return IsPendingForRemoval(member.Security, member.IsInternal);
        }

        /// <summary>
        /// Will check pending security removals
        /// </summary>
        /// <param name="selectedSymbols">Currently selected symbols</param>
        /// <param name="currentUniverse">Current universe</param>
        /// <returns>The members to be removed</returns>
        public List<RemovedMember> CheckPendingRemovals(
            HashSet<Symbol> selectedSymbols,
            Universe currentUniverse)
        {
            var result = new List<RemovedMember>();
            // remove previously deselected members which were kept in the universe because of holdings or open orders
            foreach (var kvp in _pendingRemovals.ToList())
            {
                var universeRemoving = kvp.Key;
                foreach (var member in kvp.Value.ToList())
                {
                    var isSafeToRemove = IsSafeToRemove(member, universeRemoving);
                    if (isSafeToRemove
                        ||
                        // if we are re selecting it we remove it as a pending removal
                        // else we might remove it when we do not want to do so
                        universeRemoving == currentUniverse
                        && selectedSymbols.Contains(member.Security.Symbol))
                    {
                        if (isSafeToRemove)
                        {
                            result.Add(new RemovedMember(universeRemoving, member.Security));
                        }

                        _pendingRemovals[universeRemoving].Remove(member);

                        // if there are no more pending removals for this universe let's remove it
                        if (!_pendingRemovals[universeRemoving].Any())
                        {
                            _pendingRemovals.Remove(universeRemoving);
                        }
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Helper class used to report removed universe members
        /// </summary>
        public class RemovedMember
        {
            /// <summary>
            /// Universe the security was removed from
            /// </summary>
            public Universe Universe { get; }

            /// <summary>
            /// Security that is removed
            /// </summary>
            public Security Security { get; }

            /// <summary>
            /// Initialize a new instance of <see cref="RemovedMember"/>
            /// </summary>
            /// <param name="universe"><see cref="Universe"/> the security was removed from</param>
            /// <param name="security"><see cref="Security"/> that is removed</param>
            public RemovedMember(Universe universe, Security security)
            {
                Universe = universe;
                Security = security;
            }
        }
    }
}
