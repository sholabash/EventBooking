// Search engines and link previews (WhatsApp, X) don't run the Blazor app, so they'd only see
// "Loading…". For public pages this edge function asks the API for the page's title, meta tags,
// Google Event data and a readable copy of the content, and adds them to index.html.
// If the API is slow or asleep, visitors get the normal page: it never makes a page fail.

const API = Netlify.env.get("BASH_API_URL") ?? "https://bash-event-api-9d6c5.containers.snapdeploy.app";
const TIMEOUT_MS = 3500;

const esc = (s) => String(s ?? "")
  .replaceAll("&", "&amp;").replaceAll('"', "&quot;").replaceAll("<", "&lt;").replaceAll(">", "&gt;");

export default async (request, context) => {
  const page = await context.next();
  const type = page.headers.get("content-type") ?? "";
  if (request.method !== "GET" || !type.includes("text/html")) return page;

  const url = new URL(request.url);
  let seo;
  try {
    const res = await fetch(`${API}/api/seo/page?path=${encodeURIComponent(url.pathname)}`, {
      signal: AbortSignal.timeout(TIMEOUT_MS),
      headers: { accept: "application/json" },
    });
    if (!res.ok) return page;
    seo = await res.json();
  } catch {
    return page; // API asleep or slow: the app still loads normally
  }

  const head = [
    `<meta name="description" content="${esc(seo.description)}" />`,
    `<link rel="canonical" href="${esc(seo.canonicalUrl)}" />`,
    seo.noIndex ? `<meta name="robots" content="noindex" />` : "",
    `<meta property="og:type" content="website" />`,
    `<meta property="og:site_name" content="Bash Event" />`,
    `<meta property="og:title" content="${esc(seo.title)}" />`,
    `<meta property="og:description" content="${esc(seo.description)}" />`,
    `<meta property="og:url" content="${esc(seo.canonicalUrl)}" />`,
    seo.imageUrl ? `<meta property="og:image" content="${esc(seo.imageUrl)}" />` : "",
    `<meta name="twitter:card" content="${seo.imageUrl ? "summary_large_image" : "summary"}" />`,
    // "</" inside the JSON would end the script tag early, so it's escaped.
    seo.jsonLd ? `<script type="application/ld+json">${seo.jsonLd.replaceAll("</", "<\\/")}</script>` : "",
  ].filter(Boolean).join("\n    ");

  let html = await page.text();
  html = html.replace(/<title>[\s\S]*?<\/title>/, `<title>${esc(seo.title)}</title>`);
  html = html.replace("</head>", `    ${head}\n</head>`);
  // The readable content goes where the app loads; Blazor replaces it once it starts.
  html = html.replace('<div id="app">', `<div id="app">\n${seo.bodyHtml}`);

  const headers = new Headers(page.headers);
  headers.delete("content-length");
  headers.set("cache-control", "public, max-age=0, must-revalidate");
  return new Response(html, { status: page.status, headers });
};
