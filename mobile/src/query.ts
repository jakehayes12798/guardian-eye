import { message } from "./gateway.ts";

export type Snapshot<T> = { items?: T[]; error: string };
export function loadQuery<T>(
  request: () => Promise<unknown>,
  project: (data: unknown) => T[],
  publish: (snapshot: Snapshot<T>) => void,
) {
  let live = true;
  publish({ error: "" });
  async function load() {
    try {
      const data = await request();
      if (live) publish({ items: project(data), error: "" });
    } catch (reason) {
      if (live) publish({ error: message(reason) });
    }
  }
  void load();
  return () => {
    live = false;
  };
}
