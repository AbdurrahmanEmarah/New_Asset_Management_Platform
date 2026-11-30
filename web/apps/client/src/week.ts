/** The first day of the week for a locale: 1 = Monday … 7 = Sunday. Monday when the browser can't say. */
export function firstDayOfWeek(locale: string | undefined): number {
  try {
    const l = new Intl.Locale(locale ?? 'en-GB') as Intl.Locale & { getWeekInfo?: () => { firstDay: number }; weekInfo?: { firstDay: number } };
    const day = l.getWeekInfo?.().firstDay ?? l.weekInfo?.firstDay;
    return day && day >= 1 && day <= 7 ? day : 1;
  } catch {
    return 1;
  }
}

function localDay(d: Date) {
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}

/** This calendar week as [start, next start), YYYY-MM-DD in local time, for dueAfter/dueBefore. */
export function weekBounds(today: Date, firstDay: number): { start: string; end: string } {
  const dow = today.getDay() === 0 ? 7 : today.getDay();
  const back = (dow - firstDay + 7) % 7;
  const start = new Date(today.getFullYear(), today.getMonth(), today.getDate() - back);
  const end = new Date(start.getFullYear(), start.getMonth(), start.getDate() + 7);
  return { start: localDay(start), end: localDay(end) };
}
