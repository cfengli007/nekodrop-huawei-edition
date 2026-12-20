// SPDX-License-Identifier: GPL-2.0-only
#pragma once

namespace iwx_listener {

enum class State { Absent, PhyOnly, Up };
enum class SuspendAction { Proceed, Teardown, RequestRestart };

/* Any remaining listener object, even after a partial teardown, blocks a
 * client activation. Only PHY 0 may coexist with that transition. */
constexpr State state(bool phy, bool listener_objects) {
  return listener_objects ? State::Up : phy ? State::PhyOnly : State::Absent;
}

constexpr bool may_activate_client(State listener) { return listener != State::Up; }

constexpr bool may_create(bool late, bool station_beside, bool spent) {
  return !(late && station_beside && spent);
}

constexpr SuspendAction suspend_action(bool late, bool station_beside, bool spent, State listener) {
  if (!may_create(late, station_beside, spent)) return SuspendAction::RequestRestart;
  if (late && !may_activate_client(listener)) return SuspendAction::Teardown;
  return SuspendAction::Proceed;
}

} // namespace iwx_listener
