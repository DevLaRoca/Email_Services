import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';

export default defineConfig({
  base: '/docs',
  trailingSlash: 'always',
  build: { format: 'directory' },
  integrations: [
    starlight({
      title: 'mail-services',
      defaultLocale: 'root',
      locales: { root: { label: 'Español', lang: 'es' } },
      sidebar: [
        {
          label: 'Servicio',
          items: [
            { label: 'Cómo funciona', slug: 'index' },
            { slug: 'servicio-correo' },
            { slug: 'despliegue' },
          ],
        },
        { label: 'Decisiones (ADR)', items: [{ autogenerate: { directory: 'adr' } }] },
        { label: 'Estándar', items: [{ slug: 'estandar-servicio' }] },
      ],
    }),
  ],
});
