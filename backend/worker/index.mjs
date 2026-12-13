const DAILY_LIMIT = 500;
const MINUTE_LIMIT = 15;
const pacificDay = new Intl.DateTimeFormat("sv-SE", {
  timeZone: "America/Los_Angeles", year: "numeric", month: "2-digit", day: "2-digit",
});

// One durable counter across both players, retries, restarts and releases.
export class QuizBudget {
  constructor(state) {
    this.storage = state.storage;
  }

  async fetch() {
    const limit = await this.storage.transaction(async tx => {
      const now = Date.now();
      const today = pacificDay.format(now);
      const record = await tx.get("daily");
      if (record !== undefined && (!record || !Number.isSafeInteger(record.used) ||
          record.used < 0 || !/^\d{4}-\d{2}-\d{2}$/.test(record.day) ||
          (record.pacific && (!Array.isArray(record.recent) || !record.recent.every(Number.isFinite))))) {
        return "unknown";
      }
      // Carry over the old UTC counter on the first request after the upgrade.
      const sameDay = record?.day === today ||
        (!record?.pacific && record?.day === new Date(now).toISOString().slice(0, 10));
      const used = sameDay ? record.used : 0;
      if (used >= DAILY_LIMIT) return "day";
      const recent = (record?.recent ?? []).filter(t => t > now - 60_000);
      if (recent.length >= MINUTE_LIMIT) return "minute";
      recent.push(now);
      await tx.put("daily", { day: today, pacific: true, used: used + 1, recent });
      return null;
    });
    if (limit === "unknown") return reject(503);
    return limit ? reject(429, limit) : new Response(null, { status: 204 });
  }
}

function reject(status, limit = "") {
  return new Response(null, { status, headers: { "X-Quiz-Limit": limit } });
}

export default {
  async fetch(request, env) {
    if (request.method !== "POST") return reject(405);
    const path = new URL(request.url).pathname;
    if (path !== "/reserve") return reject(404);
    const provided = request.headers.get("Authorization") || "";
    if (!env.QUIZ_TOKEN || provided !== "Bearer " + env.QUIZ_TOKEN) return reject(401);
    const budget = env.BUDGET.get(env.BUDGET.idFromName("all-quizzes"));
    return budget.fetch("https://quota/reserve", { method: "POST" });
  },
};
