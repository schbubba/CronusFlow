import { resolve } from 'node:path';
import { compile } from 'sass-embedded';
import { describe, expect, it } from 'vitest';

const css = compile(resolve(process.cwd(), 'src/styles/main.scss')).css;
const sizingCss = css
  .replaceAll('var(--touch-target)', '2.75rem')
  .replaceAll('var(--control-min-height)', '2.5rem');

function variables(block: string) {
  const result = new Map<string, string>();
  for (const match of block.matchAll(/(--[\w-]+):\s*(#[0-9a-fA-F]{6});/g)) {
    result.set(match[1], match[2]);
  }
  return result;
}

function luminance(hex: string) {
  const value = hex.slice(1);
  const channels = [0, 2, 4].map((offset) =>
    parseInt(value.slice(offset, offset + 2), 16) / 255,
  );
  const linear = channels.map((channel) =>
    channel <= 0.04045
      ? channel / 12.92
      : ((channel + 0.055) / 1.055) ** 2.4,
  );
  return linear[0] * 0.2126 + linear[1] * 0.7152 + linear[2] * 0.0722;
}

function contrast(first: string, second: string) {
  const one = luminance(first);
  const two = luminance(second);
  return (Math.max(one, two) + 0.05) / (Math.min(one, two) + 0.05);
}

function expectContrast(
  theme: Map<string, string>,
  foreground: string,
  backgrounds: string[],
  minimum: number,
) {
  const color = theme.get(foreground);
  expect(color, foreground).toBeDefined();
  for (const background of backgrounds) {
    const surface = theme.get(background);
    expect(surface, background).toBeDefined();
    expect(
      contrast(color as string, surface as string),
      `${foreground} on ${background}`,
    ).toBeGreaterThanOrEqual(minimum);
  }
}

function tokenBlock(name: string, pattern: RegExp) {
  const block = css.match(pattern)?.[1];
  expect(block, name).toBeDefined();
  return variables(block as string);
}

describe('responsive and accessibility styles', () => {
  it('provides visible focus, reduced motion, scrollable tables and touch targets', () => {
    expect(css).toMatch(
      /:where\(a, button, input, textarea, select, \[tabindex\]\):focus-visible\s*\{[^}]*outline:\s*3px solid var\(--focus\)/,
    );
    expect(css).toMatch(
      /@media \(prefers-reduced-motion: reduce\)[\s\S]*transition:\s*none !important[\s\S]*animation:\s*none !important/,
    );
    expect(css).toMatch(/\.table-wrap\s*\{[^}]*overflow-x:\s*auto/);
    expect(css).toMatch(/--control-min-height:\s*2\.5rem;/);
    expect(css).toMatch(/--touch-target:\s*2\.75rem;/);
    expect(css).toMatch(/min-height:\s*var\(--control-min-height\)/);
    expect(css).toMatch(/min-height:\s*var\(--touch-target\)/);
    expect(css).toMatch(/button\s*\{[^}]*min-height:\s*var\(--control-min-height\)/);
    expect(sizingCss).toMatch(/@media \(pointer: coarse\)[\s\S]*min-height:\s*2\.75rem[\s\S]*\.table a[\s\S]*min-height:\s*2\.75rem[\s\S]*\.scopes label,\s*\.field\.inline\s*\{[^}]*min-height:\s*2\.75rem/);
  });

  it('provides compact primary navigation on narrow screens', () => {
    expect(css).toMatch(/\.nav-menu-toggle\s*\{[^}]*display:\s*none/);
    expect(css).toMatch(
      /@media \(max-width: 800px\)[\s\S]*\.nav-menu-toggle\s*\{[^}]*display:\s*inline-flex/,
    );
    expect(css).toMatch(
      /\.primary-nav nav\[data-open=(?:'true'|true)\]\s*\{[^}]*display:\s*flex/,
    );
  });

  it('provides responsive calendar grids and coarse-pointer targets', () => {
    expect(css).toMatch(/@media \(max-width: 900px\)[\s\S]*\.calendar-filters-toggle[\s\S]*display:\s*inline-flex/);
    expect(css).toMatch(/@media \(max-width: 600px\)[\s\S]*\.calendar-grid-row[\s\S]*flex-direction:\s*column/);
    expect(sizingCss).toMatch(/@media \(pointer: coarse\)[\s\S]*\.calendar-entry[\s\S]*min-height:\s*2\.75rem/);
    expect(css).toMatch(/\.calendar-layout[\s\S]*grid-template-columns/);
  });

  it('keeps coarse-pointer overrides after component base rules', () => {
    const coarseStart = css.indexOf('@media (pointer: coarse)');
    expect(coarseStart).toBeGreaterThan(-1);
    for (const selector of [
      'button',
      '.approval-select',
      '.artifact-version-select',
      '.decision-choice',
      '.checkbox-field',
      '.calendar-entry',
    ]) {
      expect(css.indexOf(`${selector} {`), selector).toBeLessThan(coarseStart);
    }
  });

  it('meets contrast targets in light and dark themes', () => {
    const light = tokenBlock('default light theme', /:root\s*\{([\s\S]*?)\}/);
    const explicitLight = tokenBlock(
      'explicit light theme',
      /:root\[data-theme=(?:'light'|light)\]\s*\{([\s\S]*?)\}/,
    );
    const dark = tokenBlock(
      'system dark theme',
      /@media \(prefers-color-scheme: dark\)\s*\{\s*:root:not\(\[data-theme=(?:'light'|light)\]\)\s*\{([\s\S]*?)\}\s*\}/,
    );
    const explicitDark = tokenBlock(
      'explicit dark theme',
      /:root\[data-theme=(?:'dark'|dark)\]\s*\{([\s\S]*?)\}/,
    );
    expect(explicitLight).toEqual(light);
    expect(explicitDark).toEqual(dark);
    for (const theme of [light, dark]) {
      const surfaces = ['--bg', '--panel'];
      expectContrast(theme, '--text', surfaces, 4.5);
      expectContrast(theme, '--muted', surfaces, 4.5);
      expectContrast(theme, '--accent', surfaces, 4.5);
      expectContrast(theme, '--danger', surfaces, 4.5);
      expectContrast(theme, '--warning', surfaces, 4.5);
      expectContrast(theme, '--neutral', surfaces, 4.5);
      expectContrast(theme, '--waiting-text', ['--waiting-bg'], 4.5);
      expectContrast(theme, '--accent-text', ['--accent'], 4.5);
      expectContrast(theme, '--control-line', surfaces, 3);
      expectContrast(theme, '--focus', surfaces, 3);
    }
  });
});
