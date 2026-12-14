export const tabs = ["Home", "Lenses", "Ask", "Activity", "Household"] as const;
export type Tab = (typeof tabs)[number];
export type Navigation = { tab: Tab; detail: Partial<Record<Tab, string>> };
export const initial: Navigation = { tab: "Home", detail: {} };
export function navigate(
  state: Navigation,
  tab: Tab,
  detail?: string,
): Navigation {
  if (detail !== undefined || tab === state.tab)
    return { tab, detail: { ...state.detail, [tab]: detail } };
  return { ...state, tab };
}
export function back(state: Navigation): Navigation | undefined {
  if (state.detail[state.tab]) return navigate(state, state.tab);
  if (state.tab !== "Home") return navigate(state, "Home", "");
}
