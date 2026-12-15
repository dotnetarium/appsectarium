export type Style = "plain" | "bold";
export const STYLE = "plain" satisfies Style;
export const CARD = `card-${STYLE}` as const;
export let activeStyle: Style = STYLE;

export function selectStyle(style: Style) {
  activeStyle = style;
}

export function caption({ title, color = "blue" }: { title: string; color?: string }) {
  return `${color} ${title}`;
}
