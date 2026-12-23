import { expect, test } from './helpers';

const faqCanonical = 'https://garry.white-games.ru/faq';
const blogCanonical = 'https://garry.white-games.ru/blog';

interface JsonLdNode {
  '@type'?: string | string[];
  [key: string]: unknown;
}

function collectJsonLdNodes(raw: unknown, out: JsonLdNode[]): void {
  if (Array.isArray(raw)) {
    for (const item of raw) collectJsonLdNodes(item, out);
    return;
  }
  if (raw && typeof raw === 'object') {
    const node = raw as JsonLdNode;
    out.push(node);
    if (node['@graph']) collectJsonLdNodes(node['@graph'], out);
  }
}

function hasType(node: JsonLdNode, type: string): boolean {
  const value = node['@type'];
  if (Array.isArray(value)) return value.includes(type);
  return value === type;
}

async function readJsonLd(page: import('@playwright/test').Page): Promise<JsonLdNode[]> {
  const scripts = await page.locator('script[type="application/ld+json"]').allTextContents();
  expect(scripts.length, 'страница должна содержать JSON-LD').toBeGreaterThan(0);
  const nodes: JsonLdNode[] = [];
  for (const text of scripts) {
    expect(text.trim().length).toBeGreaterThan(0);
    collectJsonLdNodes(JSON.parse(text), nodes);
  }
  return nodes;
}

test('страница /faq доступна напрямую: заголовок, дуэли, canonical и JSON-LD FAQPage', async ({ page, consoleGuard }) => {
  consoleGuard.watch(page, 'faq-direct');

  await page.goto('/faq');
  await expect(page).toHaveTitle(/Частые вопросы/);
  await expect(page.getByTestId('faq-page')).toBeVisible();
  await expect(page.locator('body')).not.toContainText('{{');

  // Раздел про дуэли и раскрываемые ответы.
  const duelsSection = page.locator('#duels');
  await expect(duelsSection).toBeVisible();
  await expect(page.locator('details')).not.toHaveCount(0);
  await expect(page.locator('details summary')).not.toHaveCount(0);

  const duelDetails = duelsSection.locator('details').first();
  const duelSummary = duelDetails.locator('summary').first();
  await expect(duelSummary).toBeVisible();
  await duelSummary.click();
  await expect(duelDetails).toHaveJSProperty('open', true);
  const rewardText = ((await duelDetails.innerText()) ?? '').replace(/\s+/g, ' ').trim();
  expect(rewardText.length, 'раскрытый ответ про дуэли должен содержать осмысленный текст').toBeGreaterThan(40);

  // SEO: canonical и структурированные данные.
  await expect(page.locator('link[rel="canonical"]')).toHaveAttribute('href', faqCanonical);
  const nodes = await readJsonLd(page);
  expect(
    nodes.some((node) => hasType(node, 'FAQPage')),
    'JSON-LD должен содержать узел с @type FAQPage',
  ).toBe(true);

  // Навигация на другие статические разделы.
  await expect(page.locator('a[href="/"]').first()).toBeVisible();
  await expect(page.locator('a[href="/blog"]').first()).toBeVisible();
  await expect(page.locator('a[href="/rules"]').first()).toBeVisible();
});

test('страница /blog доступна напрямую: статьи, canonical и JSON-LD Blog', async ({ page, consoleGuard }) => {
  consoleGuard.watch(page, 'blog-direct');

  await page.goto('/blog');
  await expect(page).toHaveTitle(/Блог/);
  await expect(page.getByTestId('blog-page')).toBeVisible();
  await expect(page.locator('body')).not.toContainText('{{');

  // Ключевые статьи и минимум три материала на странице.
  for (const articleId of ['browser-wizard-game', 'first-steps', 'duels-and-progression']) {
    const article = page.locator(`article#${articleId}`);
    await expect(article).toBeVisible();
    const paragraphs = await article.locator('p').allInnerTexts();
    const longestParagraph = paragraphs.reduce((best, text) => {
      const length = text.replace(/\s+/g, ' ').trim().length;
      return Math.max(best, length);
    }, 0);
    expect(longestParagraph, `статья #${articleId} должна содержать осмысленный абзац`).toBeGreaterThan(40);
  }
  const articleCount = await page.locator('article').count();
  expect(articleCount, 'в блоге должно быть не менее трёх статей').toBeGreaterThanOrEqual(3);

  // SEO: canonical и структурированные данные.
  await expect(page.locator('link[rel="canonical"]')).toHaveAttribute('href', blogCanonical);
  const nodes = await readJsonLd(page);
  expect(
    nodes.some((node) => hasType(node, 'Blog')),
    'JSON-LD должен содержать узел с @type Blog',
  ).toBe(true);

  // Перекрёстные ссылки на FAQ и на главную.
  await expect(page.locator('a[href="/faq"]').first()).toBeVisible();
  await expect(page.locator('a[href="/"]').first()).toBeVisible();
});

test('варианты маршрутов с косой чертой и query-string отдают те же страницы, sitemap содержит абсолютные URL', async ({ page, request, consoleGuard }) => {
  consoleGuard.watch(page, 'content-routes');

  await page.goto('/faq/?from=e2e');
  await expect(page.getByTestId('faq-page')).toBeVisible();
  expect(new URL(page.url()).searchParams.get('from')).toBe('e2e');

  await page.goto('/blog?from=e2e');
  await expect(page.getByTestId('blog-page')).toBeVisible();
  expect(new URL(page.url()).searchParams.get('from')).toBe('e2e');

  await page.goto('/blog/?from=e2e');
  await expect(page.getByTestId('blog-page')).toBeVisible();
  expect(new URL(page.url()).searchParams.get('from')).toBe('e2e');

  const sitemap = await request.get('/sitemap.xml');
  expect(sitemap.ok(), 'sitemap.xml должен отдаваться').toBe(true);
  const body = await sitemap.text();
  expect(body).toContain(`<loc>${faqCanonical}</loc>`);
  expect(body).toContain(`<loc>${blogCanonical}</loc>`);
});

test('лендинг без JavaScript: ссылки на FAQ и блог видны и ведут на статические страницы', async ({ browser }) => {
  const context = await browser.newContext({
    viewport: { width: 1280, height: 800 },
    locale: 'ru-RU',
    javaScriptEnabled: false,
  });
  const page = await context.newPage();
  try {
    await page.goto('/');
    const faqLink = page.getByTestId('landing-faq-link');
    const blogLink = page.getByTestId('landing-blog-link');
    await expect(faqLink).toBeVisible();
    await expect(faqLink).toHaveAttribute('href', '/faq');
    await expect(blogLink).toBeVisible();
    await expect(blogLink).toHaveAttribute('href', '/blog');

    await faqLink.click();
    await expect(page).toHaveURL(/\/faq$/);
    await expect(page.getByTestId('faq-page')).toBeVisible();

    await page.goto('/');
    await blogLink.click();
    await expect(page).toHaveURL(/\/blog$/);
    await expect(page.getByTestId('blog-page')).toBeVisible();
  } finally {
    await context.close();
  }
});
