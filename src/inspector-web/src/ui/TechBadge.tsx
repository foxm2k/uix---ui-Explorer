import { HOST_TECH, techTitle } from '../selector/display.ts';

/** Badge with a driver name (`cdp`, `msaa`, `java`, …; SPEC-PHASE3 §11). `uia` gets a quiet variant. */
export function TechBadge({ tech, alternate = false }: { tech: string; alternate?: boolean }) {
  const kind = /^[a-z0-9-]+$/.test(tech) ? tech : 'other';
  const title = alternate ? `Also readable with ${tech}: use “Inspect with ${tech}” (${techTitle(tech)})` : techTitle(tech);
  const text = alternate ? `+${tech}` : tech;
  // role img + aria-label: accessible name = the visible text (a bare title would become the name), tooltip = description.
  return (
    <span className={`tech-badge tech-${kind}${tech === HOST_TECH ? ' host' : ''}${alternate ? ' alternate' : ''}`} title={title} role="img" aria-label={text}>
      {text}
    </span>
  );
}
