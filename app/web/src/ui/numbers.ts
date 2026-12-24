/** 3,100 as it is, larger ones shortened: 12.4 万. */
export function amount(n: number) {
  if (n < 10000) return n.toLocaleString();
  const wan = Math.round(n / 1000) / 10;
  return wan < 10000 ? `${wan.toFixed(1)} 万` : `${(n / 1e8).toFixed(2)} 亿`;
}

/** Of nothing there is no share. */
export const share = (part: number, of: number) => (of > 0 ? `${Math.round((part / of) * 100)}%` : "未提供");
