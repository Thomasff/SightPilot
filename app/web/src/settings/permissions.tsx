import { signal } from "@preact/signals";
import { Plus } from "lucide-preact";
import { useEffect, useState } from "preact/hooks";
import { onEvent, request, send, settings } from "../link";
import type { Rule } from "../memory/data";
import type { Confirm } from "../protocol";
import { t } from "../text";
import { Button, Segments } from "../ui";
import { Aside, Group, Row } from "./parts";
import { change, save } from "./save";

/** The setting a popup sent the user here for. */
export const pointed = signal<Confirm["setting"] | null>(null);

/** The built-in rules that 仅重要操作 switches off, as Lesser in DeskEx.Rules.cs. */
const LIGHT = ["close", "run", "screen"];

/** The built-in rules, null until they are there. */
function useBuiltIn() {
  const [rules, setRules] = useState<Rule[] | null>(null);
  useEffect(() => {
    const read = () => void request<{ rules?: Rule[] }>("memory.open", { page: "prefs" }).then((d) => setRules((d.rules ?? []).filter((r) => r.id)), () => undefined);
    read();
    return onEvent((e) => (e as { type: string }).type === "memory.changed" && read());
  }, []);
  return rules;
}

const turn = (ids: string[], on: boolean) => request("memory.rule.default", { ids, on });

export function PermissionsSection() {
  const { trustedDirs: dirs, commands, messages } = settings.value!;
  const rules = useBuiltIn();
  const isOn = (id: string) => rules!.find((r) => r.id === id)?.on !== false;
  const add = () => change(async () => {
    const dir = await request("host.pick-folder", {});
    const now = settings.value!.trustedDirs;
    if (dir && !now.some((d) => d.toLowerCase() === dir.toLowerCase()))
      await request("settings.set", { patch: { trustedDirs: [...now, dir] } });
  });

  const on = rules && LIGHT.filter(isOn).length;
  const actions = on === LIGHT.length ? "all" : on === 0 ? "less" : "custom";
  // Switched off by hand, whatever is chosen here.
  const others = rules?.filter((r) => !r.on && r.id !== "send" && !LIGHT.includes(r.id!)).length;
  const asked = rules && !isOn("send") ? "off" : messages;
  const say = (messages: "auto" | "ask") => change(async () => {
    await request("settings.set", { patch: { messages } });
    if (asked === "off") await turn(["send"], true);
  });
  return (
    <>
      <Group title={t("settings.permissions.when")}>
        <Row title={t("settings.actions.title")} lit={pointed.value === "actions"}
          about={rules && <>{t(`settings.actions.${actions}.about`)}{!!others && t("settings.actions.others", { count: others })}</>}>
          {rules && (
            <Segments label={t("settings.actions.label")} value={actions} onChange={(to) => to !== "custom" && void change(() => turn(LIGHT, to === "all"))}
              options={(["all", "less", ...(actions === "custom" ? ["custom" as const] : [])] as const).map((value) => ({ value, text: t(`settings.actions.${value}.title`) }))} />
          )}
        </Row>
        <Row title={t("settings.messages.title")} about={rules && t(`settings.messages.${asked}.about`)} lit={pointed.value === "messages"}>
          {rules && (
            <Segments label={t("settings.messages.label")} value={asked} onChange={(to) => to !== "off" && void say(to)}
              options={(["auto", "ask", ...(asked === "off" ? ["off" as const] : [])] as const).map((value) => ({ value, text: t(`settings.messages.${value}.title`) }))} />
          )}
        </Row>
        <Row title={t("settings.commands.title")} about={t(`settings.commands.${commands}.about`)} lit={pointed.value === "commands"}>
          <Segments label={t("settings.commands.label")} value={commands} onChange={(commands) => void save({ commands })}
            options={[{ value: "auto", text: t("settings.commands.auto.title") }, { value: "ask", text: t("settings.commands.ask.title") }]} />
        </Row>
        <Row title={t("settings.permissions.rules.title")} about={t("settings.permissions.rules.about")}>
          <Button onClick={() => send({ type: "host.manager", page: { tab: "memory" } })}>{t("settings.permissions.rules.open")}</Button>
        </Row>
      </Group>
      {asked === "auto" && <p class="aside">{t("settings.messages.note")}</p>}
      {commands === "auto" && <p class="aside">{t("settings.commands.note")}</p>}

      <h3>{t("settings.folders.title")}</h3>
      <p class="lead">{t("settings.folders.lead")}</p>
      <Group>
        {dirs.map((dir) => (
          <Row key={dir} title={<span class="path">{dir}</span>} about={/^[a-z]:\\$/i.test(dir) && <span class="bad">{t("settings.folders.wholeDrive")}</span>}>
            <Button look="quiet" aria-label={t("settings.folders.untrust", { dir })}
              onClick={() => void save({ trustedDirs: dirs.filter((d) => d !== dir) }, { text: t("settings.folders.untrusted", { dir }), undo: () => ({ trustedDirs: [...settings.value!.trustedDirs, dir] }) })}>{t("common.remove")}</Button>
          </Row>
        ))}
        {dirs.length === 0 && <Row title={t("settings.folders.none.title")} about={t("settings.folders.none.about")} />}
      </Group>
      <Button icon={<Plus size={16} />} onClick={() => void add()}>{t("settings.folders.add")}</Button>
      <Aside more={<p>{t("settings.folders.more")}</p>}>{t("settings.folders.note")}</Aside>
    </>
  );
}
