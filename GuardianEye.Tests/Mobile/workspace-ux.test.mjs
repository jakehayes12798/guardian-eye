import { test } from "node:test";
import assert from "node:assert/strict";
import { act, mount, mobileModule, screen } from "./screen.mjs";
import { AccessError, GatewayError } from "../../mobile/src/gateway.ts";
import { chrome } from "../../mobile/src/chrome.ts";

const ui = {
  Card: "Card",
  Action: "Action",
  Field: "Field",
  Label: "Label",
  usePalette: () => chrome(true, false).palette,
};
const buttons = (view) => view.find("Action").map((action) => action.title);
const labels = (view) =>
  JSON.stringify(view.find("Label").map((label) => label.children));

test("a browser login followed by a gateway failure retries the same account and preserves the mounted workspace on resume", async () => {
  const first = Promise.withResolvers();
  const resume = Promise.withResolvers();
  let listener;
  let logins = 0;
  let attempt = 0;
  let disconnect;
  const gateway = {
    connect: () =>
      [first.promise, Promise.resolve(), resume.promise][attempt++],
    close() {},
  };
  const App = mobileModule("App.tsx", {
    "react-native": {
      AppState: {
        currentState: "active",
        addEventListener: (_, listen) => {
          listener = listen;
          return {
            remove: () => {
              listener = undefined;
            },
          };
        },
      },
      useColorScheme: () => "light",
      ActivityIndicator: "ActivityIndicator",
      Image: "Image",
      ScrollView: "ScrollView",
      StatusBar: "StatusBar",
      View: "View",
      Text: "Text",
    },
    "expo-network": { useNetworkState: () => ({ isConnected: true }) },
    "react-native-safe-area-context": {
      SafeAreaProvider: "Provider",
      SafeAreaView: "SafeAreaView",
    },
    "./protection": { protect() {} },
    "./privacy": { enforcePrivacy: async () => "ready" },
    "./native": {
      client: {
        login: async () => {
          logins++;
        },
        member: async () => "fixture-member",
        clear: async () => {},
        gateway: (expired) => {
          disconnect = expired;
          return gateway;
        },
      },
    },
    "./Workspace": { Workspace: "Workspace" },
    "../assets/icon.png": "icon",
    "./ui": ui,
  }).default;

  const view = await mount(App, {});
  try {
    assert.deepEqual(buttons(view), ["Sign in"]);
    await act(async () => {
      void view.find("Action")[0].onPress();
      first.reject(new GatewayError("Synthetic gateway unavailable."));
    });
    assert.ok(buttons(view).includes("Try connecting again"));
    assert.ok(!buttons(view).includes("Sign in"));
    await view.press("Try connecting again");
    assert.equal(logins, 1);
    assert.equal(view.find("Workspace")[0].ready, true);
    await act(async () => listener("background"));
    assert.equal(view.find("Workspace")[0].ready, false);
    await act(async () => listener("active"));
    assert.match(labels(view), /Reconnecting to your home server/);
    assert.equal(view.find("Workspace")[0].ready, false);
    await act(async () => resume.resolve());
    assert.equal(view.find("Workspace")[0].ready, true);
    assert.equal(view.find("Workspace")[0].gateway, gateway);
    assert.equal(view.find("Workspace")[0].revision, 1);
    await act(async () => disconnect("Synthetic session rejected."));
    assert.equal(view.find("Workspace").length, 0);
    assert.ok(buttons(view).includes("Sign in again"));
  } finally {
    await view.close();
  }
});

test("refresh retains the card and filter until a denied read withdraws the records", async () => {
  const first = Promise.withResolvers();
  const denied = Promise.withResolvers();
  const third = Promise.withResolvers();
  let attempts = 0;
  const Results = screen("Results", {
    "react-native": { View: "View" },
    "./ui": ui,
  });
  const view = await mount(Results, {
    gateway: {
      has: () => true,
      call: () => [first.promise, denied.promise, third.promise][attempts++],
    },
    tool: "list_example",
    title: "Example balances",
    filterable: true,
    project: (data) => data,
  });
  try {
    assert.match(labels(view), /Loading/);
    await act(async () =>
      first.resolve([
        { title: "Fixture balance", value: "42 USD", detail: "" },
      ]),
    );
    await act(async () => view.find("Field")[0].onChangeText("42 usd"));
    assert.match(labels(view), /Fixture balance/);
    await view.press("Refresh");
    assert.match(labels(view), /Refreshing/);
    assert.match(labels(view), /Fixture balance/);
    await act(async () =>
      denied.reject(
        new AccessError("Access denied. Check with your operator."),
      ),
    );
    assert.doesNotMatch(labels(view), /Fixture balance/);
    assert.equal(view.find("Field")[0].value, "42 usd");
    await view.press("Clear filter");
    await view.press("Try again");
    await act(async () => third.resolve([]));
    assert.match(labels(view), /No records are available/);
  } finally {
    await view.close();
  }
});

test("Activity denial toggle changes a loaded view without refreshing the query", async () => {
  const Activity = screen("Activity", { "react-native": { View: "View" } });
  const view = await mount(Activity, {
    gateway: { has: () => true },
    open() {},
  });
  try {
    const synthetic = [
      { records: "Fixture", outcome: "allowed" },
      { records: "Fixture", outcome: "denied" },
    ];
    const before = view.find("Results")[0];
    assert.equal(before.project(synthetic).length, 2);
    await view.press("Denied attempts");
    const after = view.find("Results")[0];
    assert.deepEqual(after.args, before.args);
    assert.equal(after.refreshToken, before.refreshToken);
    assert.equal(after.project(synthetic).length, 1);
    assert.match(after.emptyMessage, /latest 50/);
  } finally {
    await view.close();
  }
});

test("guided Ask acknowledges the chosen answer and suppresses repeated requests until it settles", async () => {
  const changes = [];
  const Ask = screen("Ask", {
    "./ui": ui,
    "react-native": {
      Keyboard: { dismiss: () => changes.push("dismiss") },
      AccessibilityInfo: {
        announceForAccessibility: (notice) => changes.push(notice),
      },
    },
  });
  const view = await mount(Ask, {
    gateway: {
      has: (tool) => ["get_upcoming_due", "list_pets"].includes(tool),
    },
    detail: "Pets",
    scrollToTop: () => changes.push("top"),
  });
  try {
    const first = view.find("Action").at(-1).onPress;
    await act(async () => {
      first();
      first();
    });
    assert.equal(view.find("Results").length, 1);
    assert.deepEqual(changes.slice(0, 2), ["dismiss", "top"]);
    assert.match(changes[2], /Loading answer at the top/);
    await act(async () => view.find("Results")[0].onSettled());
    assert.equal(view.find("Results")[0].visible, true);
    assert.ok(
      view
        .find("Action")
        .some((action) =>
          action.accessibilityLabel?.startsWith("Read answer: "),
        ),
    );
    await act(async () => view.find("Field")[0].onChangeText("balances"));
    assert.match(labels(view), /No questions match/);
    await view.press("Clear search");
    assert.equal(view.find("Field")[0].value, "");
  } finally {
    await view.close();
  }
});

test("Home reads and saves pins in the correct member and perspective", async () => {
  const stores = [];
  const saved = { personal: "list_finance_accounts", household: "list_pets" };
  const Home = screen("Home", {
    "./Authority": { MonitorSignal: "MonitorSignal" },
    "./preferences": {
      loadPin: async (member, household) => {
        assert.equal(member, "fixture-member");
        return saved[household ? "household" : "personal"];
      },
      storePin: async (...args) => stores.push(args),
    },
    "react-native": { View: "View" },
  });
  const view = await mount(Home, {
    gateway: { has: () => true },
    member: "fixture-member",
    open() {},
  });
  try {
    assert.equal(view.find("Results")[0].tool, saved.personal);
    await view.press("Household overview");
    assert.equal(view.find("Results")[0].tool, saved.household);
    await view.press("Unpin this card");
    assert.deepEqual(stores, [["fixture-member", true, ""]]);
    await view.press("Personal");
    assert.equal(view.find("Results")[0].tool, saved.personal);
  } finally {
    await view.close();
  }
});

test("input outlines and focus colors meet 3:1 against the app and card tokens", () => {
  function luminance(hex) {
    const linear = [1, 3, 5].map((index) => {
      const value = Number.parseInt(hex.slice(index, index + 2), 16) / 255;
      return value <= 0.04045
        ? value / 12.92
        : ((value + 0.055) / 1.055) ** 2.4;
    });
    return linear[0] * 0.2126 + linear[1] * 0.7152 + linear[2] * 0.0722;
  }
  for (const dark of [false, true]) {
    const palette = chrome(true, dark).palette;
    for (const boundary of [palette.field, palette.accent, palette.alert]) {
      for (const adjacent of [palette.bg, palette.card]) {
        const levels = [luminance(boundary), luminance(adjacent)].sort(
          (a, b) => b - a,
        );
        assert.ok((levels[0] + 0.05) / (levels[1] + 0.05) >= 3);
      }
    }
  }
});
