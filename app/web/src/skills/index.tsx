import { signal } from "@preact/signals";
import { FolderOpen, X } from "lucide-preact";
import { useEffect, useState } from "preact/hooks";
import { connected, onEvent, request } from "../link";
import type { Event } from "../protocol";
import { Group, Row } from "../settings/parts";
import "../settings/settings.css";
import { Button, Switch } from "../ui";
import "./skills.css";

interface Skill {
  /** Its folder's, too. */
  name: string;
  description: string;
  /** "shared" with other assistants, in ~\.agents\skills: they can only be switched. */
  source: "preinstalled" | "user" | "shared";
  on: boolean;
  /** Preinstalled, and edited by the user. */
  changed: boolean;
  /** Preinstalled, and deleted by the user. */
  missing: boolean;
}

/** False: nothing was done, as what goes away would not reach the recycle bin. Then the user is asked and it is sent with `forever`. */
type Done = { done: boolean };

const skills = signal<Skill[] | null>(null);
const notice = signal<{ text: string; bad?: boolean } | null>(null);

async function reload() {
  try {
    skills.value = await request<Skill[]>("skills.list");
  } catch (e) {
    notice.value = { text: `没有读到 skill。${(e as Error).message}`, bad: true };
  }
}

/** The core tells when something changed, so the list needs no care here. */
async function act<T>(type: string, args: object, done?: string) {
  try {
    const got = await request<T>(type, args);
    notice.value = done ? { text: done } : null;
    return got;
  } catch (e) {
    notice.value = { text: (e as Error).message, bad: true };
    await reload();   // a switch shows again what is
  }
}

/** The manager window's page of skills. */
export function SkillsPage() {
  useEffect(() => {
    const stop = onEvent((e: Event | { type: "skills" }) => {
      if (e.type === "skills") void reload();
    });
    // The user may have put one into the folder.
    const again = () => void reload();
    window.addEventListener("focus", again);
    return () => {
      stop();
      window.removeEventListener("focus", again);
      notice.value = null;
    };
  }, []);
  // After the core was away, whatever is shown may be old.
  useEffect(() => {
    if (connected.value) void reload();
  }, [connected.value]);

  const all = skills.value ?? [];
  const of = (source: Skill["source"]) => all.filter((s) => s.source === source);
  const n = notice.value;
  return (
    <div class="settings skills">
      <div class="scroll">
        <div class="body">
          <h2>Skill</h2>
          <p class="lead">教助手怎么做某一类事的说明。要做的事对得上时，助手会自己去看。</p>
          {skills.value && (
            <>
              <Group title="预装的">{of("preinstalled").map((s) => <Line key={s.name} skill={s} />)}</Group>
              <Group title="你添加的">
                {of("user").map((s) => <Line key={s.name} skill={s} />)}
                {of("user").length === 0 && <Row title="还没有" about="把 skill 的文件夹放进来就能用，里面要有 SKILL.md" />}
              </Group>
              <Button icon={<FolderOpen size={16} />} onClick={() => void act("skills.open", {})}>打开文件夹</Button>
              {of("shared").length > 0 && (
                <>
                  <Group title="和其他助手共用的">{of("shared").map((s) => <Line key={s.name} skill={s} />)}</Group>
                  <p class="aside">放在你的用户文件夹里的 .agents\skills，别的助手也在用，所以这里只能开关。</p>
                </>
              )}
              <p class="aside">也可以让助手帮你下载安装，照旧会先问你。只装你信得过的：助手会照着里面的说明做，不过能读写哪些文件夹、哪些命令要问你，都不会因此放宽。</p>
            </>
          )}
        </div>
      </div>
      <div class="notice" role="status">
        {n && (
          <div class={n.bad ? "bad" : ""}>
            <span>{n.text}</span>
            <Button look="quiet" icon={<X size={14} />} label="关闭提示" onClick={() => (notice.value = null)} />
          </div>
        )}
      </div>
    </div>
  );
}

function Line({ skill: s }: { skill: Skill }) {
  /** What the user is asked to confirm, and whether they were told it cannot be brought back. */
  const [asking, setAsking] = useState<{ what: "delete" | "restore"; forever: boolean } | null>(null);

  async function go(what: "delete" | "restore", forever = false) {
    const got = await act<Done>(`skills.${what}`, { name: s.name, forever }, what === "delete" ? `“${s.name}”已删除。` : `“${s.name}”已恢复成预装的样子。`);
    if (got?.done === false) notice.value = null;
    setAsking(got?.done === false ? { what, forever: true } : null);
  }

  if (s.missing)
    return (
      <Row title={s.name} about="已删除">
        <Button aria-label={`恢复“${s.name}”`} onClick={() => void go("restore")}>恢复</Button>
      </Row>
    );
  if (asking) {
    const { what, forever } = asking;
    const old = what === "delete" ? "它" : "你改过的那份";
    return (
      <Row title={what === "delete" ? `删除“${s.name}”？` : `把“${s.name}”恢复成预装的样子？`}
        about={forever ? `${old}放不进回收站，会直接删除，找不回来。` : `${old}会放进回收站。`}>
        <Button look="danger" onClick={() => void go(what, forever)}>{what === "delete" ? "删除" : "恢复"}</Button>
        <Button onClick={() => setAsking(null)}>取消</Button>
      </Row>
    );
  }
  return (
    <Row title={<>{s.name} {s.changed && <span class="tag">改过</span>}</>} about={s.description || "没有写说明"}>
      {s.changed && <Button aria-label={`恢复“${s.name}”`} onClick={() => setAsking({ what: "restore", forever: false })}>恢复</Button>}
      {s.source !== "shared" && <Button look="danger" aria-label={`删除“${s.name}”`} onClick={() => setAsking({ what: "delete", forever: false })}>删除</Button>}
      <Switch on={s.on} label={`使用“${s.name}”`} onChange={(on) => void act("skills.set", { name: s.name, on })} />
    </Row>
  );
}
