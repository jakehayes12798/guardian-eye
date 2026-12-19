export const tabs = ["Home", "Lenses", "Ask", "Activity", "Household"] as const;
export type Tab = (typeof tabs)[number];
export type Navigation = {
  tab: Tab;
  detail: Partial<Record<Tab, string>>;
  source?: Navigation;
};
export const initial: Navigation = { tab: "Home", detail: {} };

export function navigate(
  state: Navigation,
  tab: Tab,
  detail?: string,
): Navigation {
  if (detail !== undefined || tab === state.tab)
    return { tab, detail: { ...state.detail, [tab]: detail } };
  return { tab, detail: state.detail };
}

export function follow(
  state: Navigation,
  tab: Tab,
  detail?: string,
): Navigation {
  if (state.tab === tab && state.detail[tab] === detail) return state;
  return { ...navigate(state, tab, detail ?? ""), source: state };
}

export function back(state: Navigation): Navigation | undefined {
  if (state.source) return state.source;
  if (state.detail[state.tab]) return navigate(state, state.tab);
  if (state.tab !== "Home") return navigate(state, "Home", "");
}

export function destination(state: Navigation) {
  const detail = state.detail[state.tab];
  return detail && state.tab === "Ask"
    ? "Ask about " + detail
    : detail || state.tab;
}
