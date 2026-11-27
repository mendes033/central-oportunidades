/**
 * Fundo aurora (react-bits-aurora, adapt): orbes em gradiente com deriva lenta (só transform)
 * + camada de cáusticas deformada por um filtro SVG de refração leve (feTurbulence + feDisplacementMap).
 * Decorativo: aria-hidden, sem interação, estático com prefers-reduced-motion (ver styles.css).
 */
export function Backdrop() {
  return (
    <>
      <svg className="svg-defs" width="0" height="0" aria-hidden="true" focusable="false">
        <defs>
          <filter id="liquid-refract" x="-10%" y="-10%" width="120%" height="120%" colorInterpolationFilters="sRGB">
            <feTurbulence type="fractalNoise" baseFrequency="0.006 0.011" numOctaves="2" seed="7" result="noise" />
            <feDisplacementMap in="SourceGraphic" in2="noise" scale="48" xChannelSelector="R" yChannelSelector="G" />
          </filter>
          <filter id="liquid-drop" x="-20%" y="-20%" width="140%" height="140%" colorInterpolationFilters="sRGB">
            <feTurbulence type="fractalNoise" baseFrequency="0.04" numOctaves="1" seed="3" result="n" />
            <feDisplacementMap in="SourceGraphic" in2="n" scale="5" xChannelSelector="R" yChannelSelector="B" />
          </filter>
        </defs>
      </svg>
      <div className="aurora" aria-hidden="true">
        <i className="orb orb--a" />
        <i className="orb orb--b" />
        <i className="orb orb--c" />
        <i className="orb orb--d" />
        <div className="aurora__caustics" />
        <div className="aurora__grain" />
      </div>
    </>
  );
}
