const MODEL = "@cf/qwen/qwen3.8-27b";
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
    if (!["/generate", "/grade"].includes(path)) return reject(404);
    const provided = request.headers.get("Authorization") || "";
    if (!env.QUIZ_TOKEN || provided !== "Bearer " + env.QUIZ_TOKEN) return reject(401);
    const size = Number(request.headers.get("Content-Length"));
    if (!size || size > 5 * 1024 * 1024) return reject(413);
    let input;
    try {
      input = await request.json();
    } catch {
      return reject(400);
    }
    if (!input?.schema || input.messages?.length !== 2) return reject(400);

    const budget = env.BUDGET.get(env.BUDGET.idFromName("all-quizzes"));
    const reservation = await budget.fetch("https://quota/reserve", { method: "POST" });
    if (reservation.status === 429) return reject(429, "daily");
    if (reservation.status !== 204) return reject(503);
    try {
      const result = await env.AI.run(MODEL, {
        messages: input.messages,
        max_completion_tokens: path === "/generate" ? 3000 : 700,
        temperature: path === "/generate" ? 0.25 : 0,
        chat_template_kwargs: { enable_thinking: false },
        response_format: {
          type: "json_schema",
          json_schema: { name: path.slice(1), schema: input.schema },
        },
      });
      const choice = result.choices?.[0];
      if (choice && choice.finish_reason !== "stop") return reject(502);
      const output = choice?.message?.content ?? result.response;
      const data = typeof output === "string" ? JSON.parse(output) : output;
      if (!data || typeof data !== "object") return reject(502);
      return Response.json(data, { headers: { "Cache-Control": "no-store" } });
    } catch (error) {
      // Provider errors can include student input. Never forward the body.
      if (/429|3036|quota|rate limit|allocation|neurons/i.test(String(error))) return reject(429);
      return reject(502);
    }
  },
};
