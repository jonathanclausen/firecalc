import {
  Component,
  DestroyRef,
  ElementRef,
  afterNextRender,
  computed,
  inject,
  input,
  signal,
} from '@angular/core';
import { I18n } from '../core/i18n/i18n';
import { niceStep } from './chart-scale';

const HEIGHT = 240;
const PAD = { top: 12, right: 16, bottom: 28, left: 60 };
/** With the y-axis labels drawn inside the plot, the lines run edge to edge. */
const INSIDE_PAD = { top: 12, right: 0, bottom: 28, left: 0 };
/** How far in from each edge a touch on an edge-to-edge chart reaches the first or last point. */
const TOUCH_INSET = 28;
const DAY = 86_400_000;
/** Minimum horizontal room per x-axis date label. */
const LABEL_SPACING = 84;

export interface LineSeries {
  /** Class suffix for the line colour, e.g. "value" → .line--value. */
  key: string;
  label: string;
  /** One per date; null leaves a gap, e.g. a projection that starts today. */
  values: (number | null)[];
  dashed?: boolean;
}

/** A dot on the first line at a date, e.g. a buy or sell; its text shows in the tooltip there. */
export interface ChartMark {
  date: string;
  kind: 'buy' | 'sell';
  text: string;
}

/** Lines over a daily time axis with a crosshair; values share one y-axis. */
@Component({
  selector: 'app-line-chart',
  templateUrl: './line-chart.html',
  styleUrl: './line-chart.scss',
})
export class LineChart {
  readonly dates = input.required<string[]>();
  readonly series = input.required<LineSeries[]>();
  readonly format = input.required<(value: number, compact: boolean) => string>();
  readonly ariaLabel = input.required<string>();
  /** Draw a stronger line at zero (for returns that can go negative). */
  readonly zeroLine = input(false);
  /** Fit the y-axis to the data alone, without stretching it down to zero. */
  readonly fitData = input(false);
  /** Show the legend above the plot (when there is more than one line). */
  readonly legend = input(true);
  /** Dots on the first line, drawn at the nearest point to each date in the chart. */
  readonly marks = input<ChartMark[]>([]);
  /** Labels a point on the x-axis (short) and in the tooltip; defaults to its date. */
  /** Draw the y-axis amounts inside the plot at the right, so the lines use the full width. */
  readonly axisInside = input(false);
  readonly xLabel = input<((index: number, short: boolean) => string) | null>(null);

  protected label(index: number, short: boolean) {
    const custom = this.xLabel();
    return custom
      ? custom(index, short)
      : this.i18n.date(this.dates()[index], short ? 'short' : 'long');
  }

  protected readonly i18n = inject(I18n);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly destroyRef = inject(DestroyRef);

  protected readonly width = signal(720);
  protected readonly height = HEIGHT;
  protected get pad() {
    return this.axisInside() ? INSIDE_PAD : PAD;
  }
  protected readonly hoverIndex = signal<number | null>(null);

  constructor() {
    afterNextRender(() => {
      if (typeof ResizeObserver === 'undefined') return;
      const el = this.host.nativeElement.querySelector('.chart__plot') as HTMLElement;
      const observer = new ResizeObserver(([entry]) =>
        this.width.set(Math.max(260, Math.floor(entry.contentRect.width))),
      );
      observer.observe(el);
      this.destroyRef.onDestroy(() => observer.disconnect());
    });
  }

  private readonly times = computed(() => this.dates().map((d) => Date.parse(d)));

  private readonly domain = computed(() => {
    const ts = this.times();
    const min = ts[0] ?? 0;
    const max = ts[ts.length - 1] ?? 0;
    return min === max ? [min - DAY, max + DAY] : [min, max];
  });

  private readonly innerWidth = computed(() => this.width() - this.pad.left - this.pad.right);
  private readonly innerHeight = HEIGHT - PAD.top - PAD.bottom;

  /** Ticks cover the data with nice steps; the axis includes zero when values sit near it. */
  protected readonly yTicks = computed(() => {
    const all = this.series()
      .flatMap((s) => s.values)
      .filter((v): v is number => v !== null);
    const fit = this.fitData() && all.length > 0;
    let min = fit ? Math.min(...all) : Math.min(0, ...all);
    let max = fit ? Math.max(...all) : Math.max(0, ...all);
    // A value chart far above zero starts near its data instead of squashing it at the top.
    if (!fit && !this.zeroLine() && min >= 0 && all.length) {
      const low = Math.min(...all);
      if (low > max * 0.5) min = low;
    }
    if (max === min && fit) {
      // A flat line still gets some room above and below it.
      const room = Math.abs(max) * 0.01 || 1;
      min -= room;
      max += room;
    }
    if (max === min) max = min + 1;
    const step = niceStep((max - min) / 4);
    const first = Math.floor(min / step) * step;
    const ticks: number[] = [];
    for (let v = first; v < max + step - step * 0.001; v += step)
      ticks.push(Math.round(v * 1e6) / 1e6);
    if (ticks[ticks.length - 1] < max) ticks.push(ticks[ticks.length - 1] + step);
    return ticks;
  });

  protected xAt(index: number) {
    const [min, max] = this.domain();
    return this.pad.left + ((this.times()[index] - min) / (max - min)) * this.innerWidth();
  }

  protected y(value: number) {
    const ticks = this.yTicks();
    const lo = ticks[0];
    const hi = ticks[ticks.length - 1];
    return PAD.top + this.innerHeight - ((value - lo) / (hi - lo)) * this.innerHeight;
  }

  protected readonly xTicks = computed(() => {
    const n = this.dates().length;
    const picked: number[] = [];
    for (let i = n - 1; i >= 0; i--) {
      const last = picked[picked.length - 1];
      if (last === undefined || this.labelCentre(last) - this.labelCentre(i) >= LABEL_SPACING)
        picked.push(i);
    }
    return picked.reverse();
  });

  /** Roughly where a label's middle ends up once edge labels are pushed inwards. */
  private labelCentre(index: number) {
    const x = this.xAt(index);
    return this.axisInside() ? Math.min(Math.max(x, 54), this.width() - 54) : x;
  }

  /** Edge labels on an edge-to-edge chart are aligned inwards so they stay on screen. */
  protected xLabelX(index: number) {
    const anchor = this.xAnchor(index);
    return this.xAt(index) + (anchor === 'start' ? 12 : anchor === 'end' ? -12 : 0);
  }

  protected xAnchor(index: number) {
    if (!this.axisInside()) return 'middle';
    const x = this.xAt(index);
    return x < 32 ? 'start' : x > this.width() - 32 ? 'end' : 'middle';
  }

  protected readonly paths = computed(() =>
    this.series().map((s) => ({
      ...s,
      // A null ends the line; the next value starts a new piece.
      d: s.values
        .map((v, i) =>
          v === null
            ? ''
            : `${i === 0 || s.values[i - 1] === null ? 'M' : 'L'}${this.xAt(i).toFixed(1)},${this.y(v).toFixed(1)}`,
        )
        .join(' ')
        .trim(),
    })),
  );

  /** Marks grouped by the point they sit on; marks outside the dates shown are left out. */
  protected readonly markPoints = computed(() => {
    const ts = this.times();
    const values = this.series()[0]?.values ?? [];
    if (!ts.length || !values.length) return [];
    const byIndex = new Map<number, ChartMark[]>();
    for (const mark of this.marks()) {
      const t = Date.parse(mark.date);
      // Trades a day or more outside the plotted dates don't belong on this chart.
      if (t < ts[0] - DAY || t > ts[ts.length - 1] + DAY) continue;
      const i = this.nearest(t);
      byIndex.set(i, [...(byIndex.get(i) ?? []), mark]);
    }
    return [...byIndex].map(([index, marks]) => ({
      index,
      marks,
      // A day with both buys and sells gets a dot of each, side by side.
      kinds: [...new Set(marks.map((m) => m.kind))],
    }));
  });

  protected readonly hoveredMarks = computed(() => {
    const i = this.hovered();
    return i === null ? [] : (this.markPoints().find((p) => p.index === i)?.marks ?? []);
  });

  /** The index of the point closest to a time; dates are sorted, so a binary search finds it. */
  private nearest(t: number) {
    const ts = this.times();
    let lo = 0;
    let hi = ts.length - 1;
    while (lo < hi) {
      const mid = (lo + hi) >> 1;
      if (ts[mid] < t) lo = mid + 1;
      else hi = mid;
    }
    return lo > 0 && Math.abs(ts[lo - 1] - t) <= Math.abs(ts[lo] - t) ? lo - 1 : lo;
  }

  protected readonly hovered = computed(() => {
    const i = this.hoverIndex();
    return i === null || i >= this.dates().length ? null : i;
  });

  /** On a phone the tooltip sits in the plot's far corner from the point, so it never runs off screen. */
  protected readonly narrow = computed(() => this.width() < 520);

  protected readonly tooltipFlipped = computed(() => {
    const i = this.hovered();
    return i !== null && this.xAt(i) > this.width() / 2;
  });

  protected onPointerMove(event: PointerEvent) {
    const svg = event.currentTarget as SVGElement;
    const rect = svg.getBoundingClientRect();
    const px = (event.clientX - rect.left) * (this.width() / rect.width);
    const [min, max] = this.domain();
    // Edge to edge a finger can't reach the outermost pixels, so the last (and first) days get a
    // margin: the touch area just inside each edge maps to the end of the line.
    const inset = this.axisInside() ? TOUCH_INSET : 0;
    const left = this.pad.left + inset;
    const span = Math.max(1, this.innerWidth() - 2 * inset);
    const frac = Math.min(1, Math.max(0, (px - left) / span));
    const t = min + frac * (max - min);
    const best = this.nearest(t);
    this.hoverIndex.set(best);
  }

  /** A tap on a phone leaves the point shown; a mouse moving away hides it. */
  protected onPointerLeave(event: PointerEvent) {
    if (event.pointerType === 'mouse') this.hoverIndex.set(null);
  }

  protected onKey(event: KeyboardEvent) {
    const last = this.dates().length - 1;
    const current = this.hoverIndex() ?? last;
    if (event.key === 'ArrowRight') this.hoverIndex.set(Math.min(last, current + 1));
    else if (event.key === 'ArrowLeft') this.hoverIndex.set(Math.max(0, current - 1));
    else return;
    event.preventDefault();
  }
}
