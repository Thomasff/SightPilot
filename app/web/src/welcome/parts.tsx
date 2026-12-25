import { Fragment } from "preact";
import { t } from "../text";
import { Button } from "../ui";

export const Hello = () => <p class="hello">{t("welcome.hi")}</p>;

/** @param text as keyText() has it: Ctrl + 空格 */
export const Keys = ({ text }: { text: string }) => <>{text.split(" + ").map((k, i) => <Fragment key={k}>{i > 0 && " + "}<kbd>{k}</kbd></Fragment>)}</>;

/** The key that sends. */
export const Enter = () => <kbd>{t("keys.enter")}</kbd>;

/** Comes last, so that it is not pressed before what it skips is there to read. */
export function Skip(p: { disabled?: boolean; onClick: () => void }) {
  return <Button look="quiet" class="skip" {...p}>{t("common.skip")}</Button>;
}
