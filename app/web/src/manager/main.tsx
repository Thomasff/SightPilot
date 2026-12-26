import { signal } from "@preact/signals";
import { ArrowLeft } from "lucide-preact";
import { render } from "preact";
import { useEffect, useRef } from "preact/hooks";
import { HistoryPage } from "../history";
import { onEvent, proposals, settings, updates } from "../link";
import { MemoryPage } from "../memory";
import type { Page } from "../protocol";
import { SettingsPage } from "../settings";
import { SkillsPage } from "../skills";
import { t } from "../text";
import { Button } from "../ui";
import { First } from "../welcome";
import "./manager.css";

const TABS = ["history", "memory", "skills", "settings"] as const;

const hash = location.hash.slice(1);
const page = signal<Page>({ tab: TABS.find((t) => t === hash) ?? "history" });
/** Asked for by the user, as after an error of the first task: then the settings come before the first steps. */
const aside = signal(false);
onEvent((e) => {
  if (e.type !== "host.page") return;
  page.value = e.page;
  aside.value = ["key", "settings"].includes(e.page.tab as string);
});

function Manager() {
  const tour = settings.value?.tour;
  const was = useRef(tour);
  const back = useRef(false);
  useEffect(() => {
    if (was.current && was.current !== tour) aside.value = back.current = false;
    was.current = tour;
  }, [tour]);
  if (!settings.value) return null;
  if (settings.value.welcomed && tour !== "off" && aside.value) {
    back.current = true;
    return (
      <div class="manager">
        <nav class="tabs glass"><button type="button" onClick={() => (aside.value = false)}><ArrowLeft size={15} />{t("tour.back")}</button></nav>
        <main><SettingsPage page={page.value} /></main>
      </div>
    );
  }
  if (!settings.value.welcomed || tour !== "off") return <First back={back.current} />;
  const tab = { proposals: "memory", key: "settings" }[page.value.tab as string] ?? page.value.tab;
  const keyless = !settings.value.model.hasKey && tab !== "settings";
  return (
    <div class={`manager ${keyless ? "keyless" : ""}`}>
      {keyless && <p class="no-key">{t("tabs.noKey")}<Button onClick={() => (page.value = { tab: "key" })}>{t("tabs.toKey")}</Button></p>}
      <nav class="tabs glass" role="tablist">
        {TABS.map((id) => (
          <button key={id} type="button" role="tab" aria-selected={id === tab} onClick={() => (page.value = { tab: id })}>
            {t(`tabs.${id}`)}
            {id === "memory" && proposals.value > 0 && <span class="count" data-hint={t("tabs.toReview", { count: proposals.value })}>{proposals.value}</span>}
            {id === "settings" && updates.value?.latest && <span class="new" role="img" aria-label={t("common.newVersion")} data-hint={t("common.newVersion")} />}
          </button>
        ))}
      </nav>
      <main>
        {tab === "history" ? <HistoryPage first={page.value.conversation} /> : tab === "memory" ? <MemoryPage page={page.value} /> : tab === "skills" ? <SkillsPage /> : <SettingsPage page={page.value} />}
      </main>
    </div>
  );
}

render(<Manager />, document.getElementById("app")!);
