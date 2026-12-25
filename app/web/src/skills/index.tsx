import { signal } from "@preact/signals";
import { FolderOpen, RotateCcw, Trash2, X } from "lucide-preact";
import { useEffect, useState } from "preact/hooks";
import { type Choice, More } from "../history/Menu";
import { connected, onEvent, request } from "../link";
import type { Event } from "../protocol";
import { Aside, Brief, Group, Row } from "../settings/parts";
import "../settings/settings.css";
import { t } from "../text";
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
    notice.value = { text: t("skills.failed", { why: (e as Error).message }), bad: true };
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
          <h2>{t("tabs.skills")}</h2>
          <p class="lead">{t("skills.lead")}</p>
          {skills.value && (
            <>
              <Group title={t("skills.preinstalled")}>{of("preinstalled").map((s) => <Line key={s.name} skill={s} />)}</Group>
              <Group title={t("skills.yours")}>
                {of("user").map((s) => <Line key={s.name} skill={s} />)}
                {of("user").length === 0 && <Row title={t("skills.none")} about={t("skills.noneAbout")} />}
              </Group>
              <Button icon={<FolderOpen size={16} />} onClick={() => void act("skills.open", {})}>{t("skills.folder")}</Button>
              {of("shared").length > 0 && (
                <>
                  <Group title={t("skills.shared")}>{of("shared").map((s) => <Line key={s.name} skill={s} />)}</Group>
                  <p class="aside">{t("skills.sharedAbout")}</p>
                </>
              )}
              <Aside more={<p>{t("skills.trustMore")}</p>}>{t("skills.trust")}</Aside>
            </>
          )}
        </div>
      </div>
      <div class="notice" role="status">
        {n && (
          <div class={n.bad ? "glass bad" : "glass"}>
            <span>{n.text}</span>
            <Button look="quiet" icon={<X size={14} />} label={t("common.dismiss")} onClick={() => (notice.value = null)} />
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
    const got = await act<Done>(`skills.${what}`, { name: s.name, forever }, t(`skills.${what}.done`, { name: s.name }));
    if (got?.done === false) notice.value = null;
    setAsking(got?.done === false ? { what, forever: true } : null);
  }

  if (s.missing)
    return (
      <Row title={s.name} about={t("skills.deleted")}>
        <Button aria-label={t("skills.restoreThis", { name: s.name })} onClick={() => void go("restore")}>{t("skills.restore.yes")}</Button>
      </Row>
    );
  if (asking) {
    const { what, forever } = asking;
    return (
      <Row title={t(`skills.${what}.title`, { name: s.name })}
        about={t(forever ? `skills.${what}.forever` : `skills.${what}.about`)}>
        <Button look="danger" onClick={() => void go(what, forever)}>{t(`skills.${what}.yes`)}</Button>
        <Button onClick={() => setAsking(null)}>{t("common.cancel")}</Button>
      </Row>
    );
  }
  const choices: Choice[] = [
    ...(s.changed ? [{ name: t("skills.restoreOwn"), icon: <RotateCcw size={15} />, key: "r", go: () => setAsking({ what: "restore", forever: false }) }] : []),
    { name: t("common.delete"), icon: <Trash2 size={15} />, key: "Backspace", danger: true, go: () => setAsking({ what: "delete", forever: false }) },
  ];
  return (
    <Row title={<>{s.name} {s.changed && <span class="tag">{t("skills.changed")}</span>}</>} about={s.description ? <Brief text={s.description} /> : t("skills.noAbout")}>
      {s.source !== "shared" && <More label={t("common.moreOf", { name: s.name })} choices={choices} />}
      <Switch on={s.on} label={t("skills.use", { name: s.name })} onChange={(on) => void act("skills.set", { name: s.name, on })} />
    </Row>
  );
}
