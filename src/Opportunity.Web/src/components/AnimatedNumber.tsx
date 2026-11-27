import { useEffect, useRef, useState } from 'react';

const defaultFormat = (n: number) => String(Math.round(n));

/**
 * Contador animado (kinetics-number-counter, adapt).
 * O valor final sempre existe como texto (sr-only); a animação é só visual
 * para leitores de tela.
 */
export function AnimatedNumber({ value, format = defaultFormat }: { value: number; format?: (n: number) => string }) {
  const [shown, setShown] = useState<number>(0);
  const fromRef = useRef<number>(0);

  useEffect(() => {
    if (typeof requestAnimationFrame !== 'function') {
      fromRef.current = value;
      setShown(value);
      return;
    }
    const from = fromRef.current;
    const start = performance.now();
    const duration = 900;
    let raf = 0;
    const tick = (now: number) => {
      const t = Math.min(1, (now - start) / duration);
      const eased = 1 - Math.pow(1 - t, 4);
      const v = from + (value - from) * eased;
      fromRef.current = v;
      setShown(v);
      if (t < 1) raf = requestAnimationFrame(tick);
    };
    raf = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(raf);
  }, [value]);

  return (
    <span className="num">
      <span aria-hidden="true">{format(shown)}</span>
      <span className="sr-only">{format(value)}</span>
    </span>
  );
}
