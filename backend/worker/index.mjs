const DAILY_LIMIT = 30;

// One durable counter across both players, retries, restarts and releases.
export class QuizBudget {
  constructor(state) {
    this.storage = state.storage;
  }

  async fetch() {
    const accepted = await this.storage.transaction(async tx => {
      const today = new Date().toISOString().slice(0, 10);
      const record = await tx.get("daily");
      const used = record?.day === today ? record.used : 0;
      if (used >= DAILY_LIMIT) return false;
      await tx.put("daily", { day: today, used: used + 1 });
      return true;
    });
    return new Response(null, { status: accepted ? 204 : 429 });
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
