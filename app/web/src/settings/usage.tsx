import { signal } from "@preact/signals";
import { ChevronDown, ChevronRight, Trash2 } from "lucide-preact";
import type { ComponentChildren } from "preact";
import { useEffect, useState } from "preact/hooks";
import { Sure } from "../history/Menu";
import { request, send, status } from "../link";
import { Button, Segments } from "../ui";
import { amount, share } from "../ui/numbers";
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

const GROUPS: { name: string; of: Record<string, string> }[] = [
  { name: "操作电脑", of: { fast: "快层", slow: "慢层" } },
  { name: "核对", of: { aim: "点击前核对", watch: "等待时查看", command: "审查命令" } },
  { name: "文件工作", of: { work: "后台做文件工作" } },
  { name: "语音", of: { wake: "判断是不是在叫助手" } },
  { name: "整理", of: { title: "起标题", compact: "压缩上下文", review: "任务后写记忆", memory: "记忆页的助手" } },
  { name: "设置", of: { test: "测试连接" } },
];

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
      notice.value = { text: "用量已清空。" };
    } catch (e) {
      notice.value = { text: `没能清空用量。${(e as Error).message}`, bad: true };
    }
    await load();
  };

  const custom = typeof range.value === "object";
  const now = bounds(range.value);
  const first = shown.value?.report.first;
  return (
    <div class="usage">
      <div class="when">
        <Segments label="哪段时间" value={custom || picking ? "own" : (range.value as string)}
          options={[{ value: "1", text: "今天" }, { value: "7", text: "7 天" }, { value: "30", text: "30 天" }, { value: "own", text: "自选" }]}
          onChange={(v) => {
            // Pressed again, it puts the calendar away.
            setPicking(v === "own" && !picking);
            if (v !== "own") range.value = v as Range;
          }} />
        <span class="faint">{now.from === now.to ? say(now.from) : `${say(now.from)}至 ${say(now.to)}`}</span>
      </div>
      {picking && (
        <Calendar {...now} min={first ?? today()} max={today()} onClose={() => setPicking(false)}
          onPick={(from, to) => {
            range.value = { from, to };
            setPicking(false);
          }} />
      )}
      {problem && <p class="bad" role="alert">没能读出用量。{problem} <Button onClick={() => void load()}>重试</Button></p>}
      {shown.value && !problem && <Figures {...shown.value} />}
      {first && (
        <div class="reset">
          <span class="faint">只存在本机，不记内容</span>
          <Button look="danger" icon={<Trash2 size={14} />} onClick={() => setAsking(true)}>清空用量</Button>
        </div>
      )}
      {asking && (
        <Sure title="清空全部用量？" yes="清空" onYes={() => void clear()} onClose={() => setAsking(false)}
          about={<p>所有日期的用量都会删掉，不能恢复。对话历史不受影响。</p>} />
      )}
    </div>
  );
}

function Figures({ from, to, report }: { from: Day; to: Day; report: Report }) {
  const { total } = report;
  if (total.requests === 0) return <p class="none">{report.first ? "这段时间没有用量" : "还没有用量。助手开始工作后，用了多少会记在这里。"}</p>;
  const lost = [total.cut > 0 && `${total.cut.toLocaleString()} 次被打断`, total.failed > 0 && `${total.failed.toLocaleString()} 次出错`].filter(Boolean);
  return (
    <>
      <dl class="totals">
        <div><dt>请求</dt><dd>{total.requests.toLocaleString()}</dd></div>
        <div data-hint={full(total.input)}><dt>输入</dt><dd>{amount(total.input)}</dd></div>
        <div data-hint={total.cachedOf > 0 && total.cachedOf < total.input ? `只算说明了命中多少的那部分，有 ${amount(total.input - total.cachedOf)}输入没有说明` : undefined}>
          <dt>缓存命中</dt><dd>{share(total.cached, total.cachedOf)}</dd>
        </div>
        <div data-hint={[full(total.output), total.reasoning > 0 && `其中思考 ${total.reasoning.toLocaleString()}`].filter(Boolean).join("\n") || undefined}>
          <dt>输出</dt><dd>{amount(total.output)}</dd>
        </div>
      </dl>
      {lost.length > 0 && <p class="faint">其中 {lost.join("、")}，用量未知，没有算进去</p>}
      {from !== to && <Chart key={`${from} ${to}`} from={from} to={to} days={report.days} />}
      <div class="by">
        <Segments label="怎么分" value={by.value} onChange={(v) => (by.value = v)}
          options={[{ value: "purpose", text: "按用处" }, { value: "model", text: "按模型" }, { value: "conversation", text: "按对话" }]} />
      </div>
      {by.value === "purpose" ? <Purposes list={report.purposes} />
        : by.value === "model" ? <Models list={report.models} />
        : <Conversations list={report.conversations} missing={from < report.conversationsFrom ? report.conversationsFrom : undefined} />}
    </>
  );
}

/** What a shortened number stands for; nothing where it is not shortened. */
const full = (n: number) => (n < 10000 ? undefined : n.toLocaleString());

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
  const name = (c: Column) => (c.from === c.to ? say(c.from) : `${say(c.from)}至 ${say(c.to)}`);
  const words = (c: Column) => (c.requests === 0 ? ["没有用量"]
    : [`命中缓存 ${amount(c.hit)}`, `未命中 ${amount(c.missed)}`, ...(untold ? [`未提供 ${amount(c.untold)}`] : []), `输出 ${amount(c.output)}`]);
  return (
    <section class="chart">
      <header>
        <h3>{weekly ? "每周的输入" : "每天的输入"}</h3>
        <span class="key hit">命中缓存</span>
        <span class="key missed">未命中</span>
        {untold && <span class="key untold" data-hint="接口没说命中了多少">未提供</span>}
      </header>
      <div class="plot">
        {[top, top / 2].map((n) => <span key={n} class="line" style={{ bottom: `${(n / top) * 100}%` }}>{scale(n)}</span>)}
        <div class="columns" role="list" onPointerLeave={() => setOver(undefined)}>
          {list.map((c, i) => (
            <div key={c.from} role="listitem" aria-label={`${name(c)}：${words(c).join("，")}`} onPointerEnter={() => setOver(i)}>
              {(["untold", "missed", "hit"] as const).map((part) => c[part] > 0 && <i key={part} class={part} style={{ height: `${(c[part] / top) * 100}%` }} />)}
            </div>
          ))}
        </div>
        {at && (
          <div class={over! < list.length / 2 ? "tip" : "tip left"} aria-hidden="true" style={{ "--at": (over! + 0.5) / list.length }}>
            <b>{name(at)}</b>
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
      <thead><tr><th scope="col">{of}</th><th scope="col">请求</th><th scope="col">输入</th><th scope="col">命中</th><th scope="col">输出</th></tr></thead>
      <tbody>{children}</tbody>
    </table>
  );
}

/** `most` is the largest input of the table, which the line under each is measured by. */
function Line({ of, most, children }: { of: Usage; most?: number; children: ComponentChildren }) {
  return (
    <tr class={most === undefined ? "part" : undefined}>
      <th scope="row">{children}</th>
      <td>{of.requests.toLocaleString()}</td>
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
    { name: "其他", of: {} as Record<string, string>, list: list.filter((p) => !known.has(p.purpose)) },
  ].filter((g) => g.list.length > 0).map((g) => ({ ...g, sum: add(g.list) })).sort((a, b) => b.sum.input - a.sum.input);
  const most = largest(groups.map((g) => g.sum));
  const toggle = (name: string) => {
    const now = new Set(unfolded.value);
    if (!now.delete(name)) now.add(name);
    unfolded.value = now;
  };
  return (
    <Table of="用处">
      {groups.flatMap((g) => {
        const open = unfolded.value.has(g.name);
        const Chevron = open ? ChevronDown : ChevronRight;
        return [
          <Line key={g.name} of={g.sum} most={most}>
            {g.name === "其他" ? <span class="name">{g.name}</span>
              : <button type="button" class="name" aria-expanded={open} onClick={() => toggle(g.name)}><Chevron size={14} />{g.name}</button>}
          </Line>,
          ...(open ? g.list.map((p) => <Line key={p.purpose} of={p}><span class="name">{g.of[p.purpose]}</span></Line>) : []),
        ];
      })}
    </Table>
  );
}

function Models({ list }: { list: Report["models"] }) {
  const most = largest(list);
  return (
    <Table of="模型">
      {list.map((m) => (
        <Line key={`${m.host} ${m.model} ${m.quick}`} of={m} most={most}>
          <span class="name"><span class="cut" data-hint={m.model}>{m.model}</span>{m.quick && <span class="tag">快速</span>}</span>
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
        <Table of="用得最多的对话">
          {list.map((c) => (
            <Line key={c.id ?? c.kind} of={c} most={most}>
              {c.kind === "open"
                ? <button type="button" class="name link" data-hint={c.title} onClick={() => send({ type: "host.manager", page: { tab: "history", conversation: c.id } })}><span class="cut">{c.title}</span></button>
                : <span class="name">{c.kind === "idle" ? "没有任务时" : "已删除的对话"}</span>}
            </Line>
          ))}
        </Table>
      )}
      {missing && <p class="aside">{say(missing)}之前的记录不分对话，没有列在这里。</p>}
    </>
  );
}
