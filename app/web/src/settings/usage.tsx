import { signal } from "@preact/signals";
import { ChevronDown, ChevronRight, Trash2 } from "lucide-preact";
import type { ComponentChildren } from "preact";
import { useEffect, useState } from "preact/hooks";
import { Sure } from "../history/Menu";
import { request, send, status } from "../link";
import { type Key, t } from "../text";
import { amount, count } from "../text/format";
import { Button, Segments } from "../ui";
import { share } from "../ui/numbers";
import { Calendar, type Day, parts, plus, say, today, weekday } from "./calendar";
import { notice } from "./save";

// Requests to the core used here, see docs/usage-stats.md:
//   usage.query {from, to}   -> Report; both days are included
//   usage.clear {}

/** Sums over some requests. Those cut off or failed are counted among `requests`, but add no tokens. */
interface Usage {
  requests: number;
  cut: number;
  failed: number;
  /** All of it, whether `cached` or not. */
  input: number;
  /** Thinking included, which is `reasoning`. */
  output: number;
  reasoning: number;
  images: number;
  cached: number;
  /** Input of the requests that told how much was cached. 0: nobody knows the hit rate. */
  cachedOf: number;
}

interface Report {
  /** The first day with any record. */
  first: Day | null;
  total: Usage;
  /** Only days with requests, oldest first. */
  days: (Usage & { date: Day })[];
  purposes: (Usage & { purpose: string })[];
  models: (Usage & { host: string; model: string; quick: boolean })[];
  /** The ten that used most. "idle": while no task ran. "deleted": those that are gone, together. */
  conversations: (Usage & { kind: "open" | "idle" | "deleted"; id?: string; title?: string })[];
  /** Earlier days do not tell conversations apart. */
  conversationsFrom: Day;
}

const GROUPS: { name: Key; of: Record<string, Key> }[] = [
  { name: "usage.for.computer", of: { fast: "usage.for.fast", slow: "usage.for.slow" } },
  { name: "usage.for.checks", of: { aim: "usage.for.aim", watch: "usage.for.watch", command: "usage.for.command" } },
  { name: "usage.for.files", of: { work: "usage.for.work" } },
  { name: "usage.for.voice", of: { wake: "usage.for.wake" } },
  { name: "usage.for.tidy", of: { title: "usage.for.title", compact: "usage.for.compact", review: "usage.for.review", memory: "usage.for.memory" } },
  { name: "usage.for.settings", of: { test: "usage.for.test" } },
];
const OTHER: Key = "usage.for.other";

const WEEKS_FROM = 91;   // days; more columns than that are too thin to tell apart
const LABELS = 8;

type Range = "1" | "7" | "30" | { from: Day; to: Day };
type By = "purpose" | "model" | "conversation";

// Kept while the user looks at another page.
const range = signal<Range>("7");
const by = signal<By>("purpose");
const unfolded = signal<ReadonlySet<string>>(new Set());
const shown = signal<{ from: Day; to: Day; report: Report } | null>(null);
let asked = 0;

const span = (from: Day, to: Day) => (from === to ? say(from) : t("usage.span", { from: say(from), to: say(to) }));
const bounds = (r: Range) => (typeof r === "object" ? r : { from: plus(today(), 1 - Number(r)), to: today() });

export function UsageSection() {
  const [problem, setProblem] = useState("");
  const [picking, setPicking] = useState(false);
  const [asking, setAsking] = useState(false);

  const load = async () => {
    const mine = ++asked;
    const { from, to } = bounds(range.value);
    try {
      const report = await request<Report>("usage.query", { from, to });
      if (mine !== asked) return;
      shown.value = { from, to, report };
      setProblem("");
    } catch (e) {
      if (mine === asked) setProblem((e as Error).message);
    }
  };
  // Again whenever a task ends.
  useEffect(() => void load(), [range.value, status.value.endedAt]);

  const clear = async () => {
    try {
      await request("usage.clear");
      notice.value = { text: t("usage.cleared") };
    } catch (e) {
      notice.value = { text: t("usage.notCleared", { why: (e as Error).message }), bad: true };
    }
    await load();
  };

  const custom = typeof range.value === "object";
  const now = bounds(range.value);
  const first = shown.value?.report.first;
  return (
    <div class="usage">
      <div class="when">
        <Segments label={t("usage.when")} value={custom || picking ? "own" : (range.value as string)}
          options={[{ value: "1", text: t("usage.today") }, { value: "7", text: t("usage.week") }, { value: "30", text: t("usage.month") }, { value: "own", text: t("usage.own") }]}
          onChange={(v) => {
            // Pressed again, it puts the calendar away.
            setPicking(v === "own" && !picking);
            if (v !== "own") range.value = v as Range;
          }} />
        <span class="faint">{span(now.from, now.to)}</span>
      </div>
      {picking && (
        <Calendar {...now} min={first ?? today()} max={today()} onClose={() => setPicking(false)}
          onPick={(from, to) => {
            range.value = { from, to };
            setPicking(false);
          }} />
      )}
      {problem && <p class="bad" role="alert">{t("usage.unread", { why: problem })} <Button onClick={() => void load()}>{t("common.retry")}</Button></p>}
      {shown.value && !problem && <Figures {...shown.value} />}
      {first && (
        <div class="reset">
          <span class="faint">{t("usage.local")}</span>
          <Button look="danger" icon={<Trash2 size={14} />} onClick={() => setAsking(true)}>{t("usage.clear")}</Button>
        </div>
      )}
      {asking && (
        <Sure title={t("usage.clearTitle")} yes={t("usage.clearYes")} onYes={() => void clear()} onClose={() => setAsking(false)}
          about={<p>{t("usage.clearAbout")}</p>} />
      )}
    </div>
  );
}

function Figures({ from, to, report }: { from: Day; to: Day; report: Report }) {
  const { total } = report;
  if (total.requests === 0) return <p class="none">{report.first ? t("usage.noneThen") : t("usage.none")}</p>;
  const lost = [total.cut > 0 && t("usage.cut", { n: count(total.cut) }), total.failed > 0 && t("usage.failed", { n: count(total.failed) })].filter(Boolean);
  return (
    <>
      <dl class="totals">
        <div><dt>{t("usage.requests")}</dt><dd>{count(total.requests)}</dd></div>
        <div data-hint={full(total.input)}><dt>{t("usage.input")}</dt><dd>{amount(total.input)}</dd></div>
        <div data-hint={total.cachedOf > 0 && total.cachedOf < total.input ? t("usage.partly", { n: amount(total.input - total.cachedOf) }) : undefined}>
          <dt>{t("usage.cached")}</dt><dd>{share(total.cached, total.cachedOf)}</dd>
        </div>
        <div data-hint={[full(total.output), total.reasoning > 0 && t("usage.reasoning", { n: count(total.reasoning) })].filter(Boolean).join("\n") || undefined}>
          <dt>{t("usage.output")}</dt><dd>{amount(total.output)}</dd>
        </div>
      </dl>
      {lost.length > 0 && <p class="faint">{t("usage.lost", { what: lost.join(t("common.comma")) })}</p>}
      {from !== to && <Chart key={`${from} ${to}`} from={from} to={to} days={report.days} />}
      <div class="by">
        <Segments label={t("usage.by")} value={by.value} onChange={(v) => (by.value = v)}
          options={[{ value: "purpose", text: t("usage.byPurpose") }, { value: "model", text: t("usage.byModel") }, { value: "conversation", text: t("usage.byChat") }]} />
      </div>
      {by.value === "purpose" ? <Purposes list={report.purposes} />
        : by.value === "model" ? <Models list={report.models} />
        : <Conversations list={report.conversations} missing={from < report.conversationsFrom ? report.conversationsFrom : undefined} />}
    </>
  );
}

/** What a shortened number stands for; nothing where it is not shortened. */
const full = (n: number) => (n < 10000 ? undefined : count(n));

// ---------- the chart ----------

interface Column { from: Day; to: Day; input: number; hit: number; missed: number; untold: number; output: number; requests: number }

/** One for each day, or for each week, Monday first, where that would be too many. */
function columns(from: Day, to: Day, days: Report["days"]) {
  const list: Column[] = [];
  const weekly = plus(from, WEEKS_FROM - 1) <= to;
  const known = new Map(days.map((d) => [d.date, d]));
  for (let day = from; day <= to; day = plus(day, 1)) {
    if (list.length === 0 || !weekly || weekday(day) === 0) list.push({ from: day, to: day, input: 0, hit: 0, missed: 0, untold: 0, output: 0, requests: 0 });
    const c = list.at(-1)!;
    c.to = day;
    const d = known.get(day);
    if (!d) continue;
    c.input += d.input;
    c.hit += d.cached;
    c.missed += d.cachedOf - d.cached;
    c.untold += d.input - d.cachedOf;
    c.output += d.output;
    c.requests += d.requests;
  }
  return { list, weekly };
}

/** The next number worth a line of its own, at or above. */
function round(n: number) {
  const unit = 10 ** Math.floor(Math.log10(n));
  return [1, 2, 4, 5, 8, 10].find((k) => k * unit >= n)! * unit;
}

const short = (day: Day) => parts(day).slice(1).join("/");
const scale = (n: number) => amount(n).replace(".0 ", " ");

function Chart({ from, to, days }: { from: Day; to: Day; days: Report["days"] }) {
  const [over, setOver] = useState<number>();
  const { list, weekly } = columns(from, to, days);
  const top = round(Math.max(1, ...list.map((c) => c.input)));
  const untold = list.some((c) => c.untold > 0);
  const every = Math.ceil(list.length / LABELS);
  const at = over === undefined ? undefined : list[over];
  const words = (c: Column) => (c.requests === 0 ? [t("usage.empty")]
    : [t("usage.hitN", { n: amount(c.hit) }), t("usage.missedN", { n: amount(c.missed) }), ...(untold ? [t("usage.untoldN", { n: amount(c.untold) })] : []), t("usage.outputN", { n: amount(c.output) })]);
  return (
    <section class="chart">
      <header>
        <h3>{weekly ? t("usage.weekly") : t("usage.daily")}</h3>
        <span class="key hit">{t("usage.hit")}</span>
        <span class="key missed">{t("usage.missed")}</span>
        {untold && <span class="key untold" data-hint={t("usage.untoldAbout")}>{t("usage.untold")}</span>}
      </header>
      <div class="plot">
        {[top, top / 2].map((n) => <span key={n} class="line" style={{ bottom: `${(n / top) * 100}%` }}>{scale(n)}</span>)}
        <div class="columns" role="list" onPointerLeave={() => setOver(undefined)}>
          {list.map((c, i) => (
            <div key={c.from} role="listitem" aria-label={t("usage.column", { when: span(c.from, c.to), what: words(c).join(t("common.clause")) })} onPointerEnter={() => setOver(i)}>
              {(["untold", "missed", "hit"] as const).map((part) => c[part] > 0 && <i key={part} class={part} style={{ height: `${(c[part] / top) * 100}%` }} />)}
            </div>
          ))}
        </div>
        {at && (
          <div class={over! < list.length / 2 ? "tip" : "tip left"} aria-hidden="true" style={{ "--at": (over! + 0.5) / list.length }}>
            <b>{span(at.from, at.to)}</b>
            {words(at).map((w) => <span key={w}>{w}</span>)}
          </div>
        )}
      </div>
      <div class="dates" aria-hidden="true">
        {list.map((c, i) => i % every === 0 && <span key={c.from} style={{ "--at": (i + 0.5) / list.length }}>{short(c.from)}</span>)}
      </div>
    </section>
  );
}

// ---------- the tables ----------

function Table({ of, children }: { of: string; children: ComponentChildren }) {
  return (
    <table>
      <thead><tr><th scope="col">{of}</th><th scope="col">{t("usage.requests")}</th><th scope="col">{t("usage.input")}</th><th scope="col">{t("usage.hits")}</th><th scope="col">{t("usage.output")}</th></tr></thead>
      <tbody>{children}</tbody>
    </table>
  );
}

/** `most` is the largest input of the table, which the line under each is measured by. */
function Line({ of, most, children }: { of: Usage; most?: number; children: ComponentChildren }) {
  return (
    <tr class={most === undefined ? "part" : undefined}>
      <th scope="row">{children}</th>
      <td>{count(of.requests)}</td>
      <td>
        <span data-hint={full(of.input)}>{amount(of.input)}</span>
        {most !== undefined && <i class="much" style={{ width: `${(of.input / Math.max(1, most)) * 90}%` }} />}
      </td>
      <td class={of.cachedOf > 0 ? undefined : "untold"}>{share(of.cached, of.cachedOf)}</td>
      <td><span data-hint={full(of.output)}>{amount(of.output)}</span></td>
    </tr>
  );
}

const largest = (list: Usage[]) => Math.max(...list.map((u) => u.input));

function add(list: Usage[]): Usage {
  const sum: Usage = { requests: 0, cut: 0, failed: 0, input: 0, output: 0, reasoning: 0, images: 0, cached: 0, cachedOf: 0 };
  for (const u of list) for (const k of Object.keys(sum) as (keyof Usage)[]) sum[k] += u[k];
  return sum;
}

function Purposes({ list }: { list: Report["purposes"] }) {
  const known = new Set(GROUPS.flatMap((g) => Object.keys(g.of)));
  const groups = [
    ...GROUPS.map((g) => ({ ...g, list: list.filter((p) => p.purpose in g.of) })),
    // A newer core may tell of some that have no name here.
    { name: OTHER, of: {} as Record<string, Key>, list: list.filter((p) => !known.has(p.purpose)) },
  ].filter((g) => g.list.length > 0).map((g) => ({ ...g, sum: add(g.list) })).sort((a, b) => b.sum.input - a.sum.input);
  const most = largest(groups.map((g) => g.sum));
  const toggle = (name: Key) => {
    const now = new Set(unfolded.value);
    if (!now.delete(name)) now.add(name);
    unfolded.value = now;
  };
  return (
    <Table of={t("usage.purpose")}>
      {groups.flatMap((g) => {
        const open = unfolded.value.has(g.name);
        const Chevron = open ? ChevronDown : ChevronRight;
        return [
          <Line key={g.name} of={g.sum} most={most}>
            {g.name === OTHER ? <span class="name">{t(g.name)}</span>
              : <button type="button" class="name" aria-expanded={open} onClick={() => toggle(g.name)}><Chevron size={14} />{t(g.name)}</button>}
          </Line>,
          ...(open ? g.list.map((p) => <Line key={p.purpose} of={p}><span class="name">{g.of[p.purpose] && t(g.of[p.purpose])}</span></Line>) : []),
        ];
      })}
    </Table>
  );
}

function Models({ list }: { list: Report["models"] }) {
  const most = largest(list);
  return (
    <Table of={t("usage.model")}>
      {list.map((m) => (
        <Line key={`${m.host} ${m.model} ${m.quick}`} of={m} most={most}>
          <span class="name"><span class="cut" data-hint={m.model}>{m.model}</span>{m.quick && <span class="tag">{t("usage.quick")}</span>}</span>
          <small class="cut" data-hint={m.host}>{m.host}</small>
        </Line>
      ))}
    </Table>
  );
}

function Conversations({ list, missing }: { list: Report["conversations"]; missing?: Day }) {
  const most = largest(list);
  return (
    <>
      {list.length > 0 && (
        <Table of={t("usage.chats")}>
          {list.map((c) => (
            <Line key={c.id ?? c.kind} of={c} most={most}>
              {c.kind === "open"
                ? <button type="button" class="name link" data-hint={c.title} onClick={() => send({ type: "host.manager", page: { tab: "history", conversation: c.id } })}><span class="cut">{c.title}</span></button>
                : <span class="name">{c.kind === "idle" ? t("usage.idle") : t("usage.deleted")}</span>}
            </Line>
          ))}
        </Table>
      )}
      {missing && <p class="aside">{t("usage.missing", { day: say(missing) })}</p>}
    </>
  );
}
