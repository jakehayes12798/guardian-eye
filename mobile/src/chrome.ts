const dark = {
  bg: "#101e30",
  card: "#1a2c42",
  text: "#f5f9fe",
  muted: "#bbcadd",
  accent: "#83e3d6",
  bronze: "#f7c27d",
  line: "#364b64",
  field: "#8eabc4",
  alert: "#ffc68a",
  button: "#86e0d4",
  onButton: "#0d2831",
};
const light = {
  bg: "#f4f6f8",
  card: "#ffffff",
  text: "#13263e",
  muted: "#465d75",
  accent: "#006c69",
  bronze: "#854a13",
  line: "#d8e0e7",
  field: "#607b94",
  alert: "#823b1a",
  button: "#116860",
  onButton: "#ffffff",
};
export function chrome(workspace: boolean, darkMode: boolean) {
  const night = !workspace || darkMode;
  const palette = night ? dark : light;
  return {
    palette,
    barStyle: night ? ("light-content" as const) : ("dark-content" as const),
  };
}
