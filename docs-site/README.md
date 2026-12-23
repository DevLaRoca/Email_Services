# docs-site

Sitio de documentación técnica de mail-services (Astro + Starlight). Lo sirve el propio servicio en `/docs/`.

- `npm ci` instala las dependencias.
- `npm run dev` levanta el sitio en `http://localhost:4321/docs/`.
- `npm run build` genera `dist/`; el pipeline lo copia a `docs-site` dentro de la carpeta publicada.

El contenido se edita en `docs/` (carpeta raíz del repositorio), no en `docs-site/src/content/docs/`: `scripts/sync-docs.mjs` lo copia en cada `dev` y `build`, y esa carpeta no se versiona.
