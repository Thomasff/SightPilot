import { t } from "../text";

/** Of nothing there is no share. */
export const share = (part: number, of: number) => (of > 0 ? `${Math.round((part / of) * 100)}%` : t("numbers.unknown"));
