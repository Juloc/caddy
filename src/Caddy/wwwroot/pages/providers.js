/* DNS providers (the accounts that prove names and write records). Built in step 4 of the redesign. */
import { t } from '/base/i18n.js';
import { h, emptyState } from '/base/base.js';

export async function providersPage() {
  return { title: t('nav.providers'), body: h('div', { class: 'page' }, emptyState({ icon: 'key', title: t('nav.providers') })) };
}
