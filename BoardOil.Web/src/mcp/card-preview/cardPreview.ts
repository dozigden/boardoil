import cardCss from './cardPreview.css?inline';
import boardStyleCss from '../../shared/styles/card-tag-styles.css?inline';
import { resolveSlickGooColour } from '../../board/utils/slickGooAdapter';
import type { Slick } from '../../shared/types/boardTypes';
import { getCardSurfaceClassList, getCardSurfaceStyle } from '../../shared/utils/cardTypeStyles';
import { getTagPillClassList, getTagPillStyle } from '../../shared/utils/tagStyles';
import type { StylePresentation } from '../../shared/utils/styleTypes';

interface PreviewTag extends StylePresentation {
  name: string;
  emoji: string | null;
}

interface CardSnapshot {
  id: number;
  title: string;
  cardTypeEmoji?: string | null;
  assignedUserDisplayName?: string | null;
  slickId?: number | null;
  slick?: Pick<Slick, 'name' | 'styleName' | 'stylePropertiesJson'> | null;
  archivedAtUtc?: string;
  archivedSlickName?: string | null;
  archivedSlickStyle?: Pick<Slick, 'styleName' | 'stylePropertiesJson'> | null;
  completedChecklistItemCount?: number;
  totalChecklistItemCount?: number;
  tags: PreviewTag[];
}

interface PreviewMetadata {
  enabled?: boolean;
  cardUrl?: string;
  cardTypeStyle?: StylePresentation;
}

interface ToolResult {
  isError?: boolean;
  structuredContent?: CardSnapshot;
  _meta?: { 'io.boardoil/cardPreview'?: PreviewMetadata };
}

interface HostContext { theme?: string; }

type RequestId = number | string;

type AppMessage =
  | { method: string; params?: object; id?: RequestId }
  | { id: RequestId; result: object };

interface HostMessage {
  jsonrpc?: string;
  id?: RequestId;
  method?: string;
  result?: { hostCapabilities?: { openLinks?: object }; hostContext?: HostContext };
  params?: HostContext | ToolResult;
}

const style = document.createElement('style');
style.textContent = cardCss + '\n' + boardStyleCss;
document.head.append(style);

const root = document.querySelector('main')!;
const status = root.querySelector<HTMLParagraphElement>('p[role=status]')!;
const card = root.querySelector('article')!;
const title = card.querySelector('a')!;
const emoji = card.querySelector('.type-emoji')!;
const cardNumber = card.querySelector('.card-number')!;
const assignee = card.querySelector<HTMLParagraphElement>('.assignee')!;
const footer = card.querySelector('footer')!;
const tags = card.querySelector('ul')!;
const progress = card.querySelector<HTMLElement>('.checklist')!;
const counts = progress.querySelector('span')!;

function render(result: ToolResult) {
  const metadata = result._meta?.['io.boardoil/cardPreview'];
  root.hidden = metadata?.enabled === false;
  if (root.hidden) {
    return;
  }

  const data = result.structuredContent;
  if (result.isError || typeof data?.title !== 'string' || !Number.isSafeInteger(data.id)) {
    showStatus('Card unavailable.');
    return;
  }

  status.hidden = true;
  card.hidden = false;
  const cardTypeStyle = metadata?.cardTypeStyle ?? null;
  card.className = getCardSurfaceClassList(cardTypeStyle).join(' ');
  card.removeAttribute('style');
  Object.assign(card.style, getCardSurfaceStyle(cardTypeStyle));

  const archived = data.archivedAtUtc !== undefined;
  const slickName = archived ? data.archivedSlickName : data.slick?.name;
  const slickColour = archived
    ? resolveSlickGooColour(data.archivedSlickStyle, null)
    : resolveSlickGooColour(data.slick, data.slickId ?? null);
  if (slickColour) {
    card.style.setProperty('--preview-slick-colour', slickColour);
    card.classList.add('has-slick');
  }
  if (slickName) {
    card.setAttribute('aria-description', 'Slick: ' + slickName);
  } else {
    card.removeAttribute('aria-description');
  }

  title.textContent = data.title;
  title.removeAttribute('href');
  if (metadata?.cardUrl && URL.canParse(metadata.cardUrl)) {
    const url = new URL(metadata.cardUrl);
    if (url.protocol === 'https:' || url.protocol === 'http:') {
      title.href = url.href;
      title.target = '_blank';
      title.rel = 'noopener noreferrer';
    }
  }

  emoji.textContent = data.cardTypeEmoji ?? '';
  cardNumber.textContent = '#' + data.id;
  assignee.textContent = data.assignedUserDisplayName ?? '';
  assignee.hidden = !data.assignedUserDisplayName;

  tags.replaceChildren(...data.tags.map(tag => {
    const item = document.createElement('li');
    if (tag.emoji) {
      const decoration = document.createElement('span');
      decoration.setAttribute('aria-hidden', 'true');
      decoration.textContent = tag.emoji + ' ';
      item.append(decoration);
    }
    item.append(tag.name);
    item.classList.add(...getTagPillClassList(tag));
    Object.assign(item.style, getTagPillStyle(tag));
    return item;
  }));
  tags.hidden = !tags.childElementCount;
  const { completedChecklistItemCount: completed, totalChecklistItemCount: total } = data;
  progress.hidden = true;
  if (total !== undefined && total > 0 && completed !== undefined) {
    counts.textContent = completed + '/' + total;
    progress.setAttribute('aria-label', completed + ' of ' + total + ' checklist items complete');
    progress.hidden = false;
  }
  footer.hidden = tags.hidden && progress.hidden;
}

function showStatus(message: string) {
  root.hidden = false;
  card.hidden = true;
  status.hidden = false;
  status.textContent = message;
}

const host = window.parent;
const listeners = new AbortController();
const resizeObserver = new ResizeObserver(notifySize);
const initialiseRequestId = 1;
let nextRequestId = initialiseRequestId + 1;
let hostOrigin = '*';
let ready = false;
let canOpenLinks = false;
let height = -1;

function send(message: AppMessage) {
  host.postMessage({ jsonrpc: '2.0', ...message }, hostOrigin);
}

function setTheme(context?: HostContext) {
  if (context?.theme === 'light' || context?.theme === 'dark') {
    document.documentElement.dataset.theme = context.theme;
  }
}

function notifySize() {
  const measuredHeight = Math.ceil(root.getBoundingClientRect().height);
  if (ready && measuredHeight !== height) {
    height = measuredHeight;
    send({ method: 'ui/notifications/size-changed', params: { height } });
  }
}

window.addEventListener('message', ({ source, origin, data }: MessageEvent<HostMessage>) => {
  if (source !== host || data?.jsonrpc !== '2.0' || (hostOrigin !== '*' && origin !== hostOrigin)) {
    return;
  }

  if (!ready && data.id === initialiseRequestId && data.result) {
    ready = true;
    if (origin !== 'null') {
      hostOrigin = origin;
    }
    canOpenLinks = Boolean(data.result.hostCapabilities?.openLinks);
    setTheme(data.result.hostContext);
    send({ method: 'ui/notifications/initialized' });
    notifySize();
    return;
  }

  if (!ready) {
    return;
  }

  switch (data.method) {
    case 'ui/notifications/tool-result':
      if (data.params) {
        render(data.params as ToolResult);
      }
      break;
    case 'ui/notifications/tool-cancelled':
      showStatus('Card request cancelled.');
      break;
    case 'ui/notifications/host-context-changed':
      setTheme(data.params as HostContext | undefined);
      break;
    case 'ping':
      if (data.id !== undefined) {
        send({ id: data.id, result: {} });
      }
      break;
    case 'ui/resource-teardown':
      if (data.id !== undefined) {
        resizeObserver.disconnect();
        listeners.abort();
        send({ id: data.id, result: {} });
      }
      break;
  }
}, { signal: listeners.signal });

title.addEventListener('click', event => {
  if (canOpenLinks && title.hasAttribute('href') && !event.metaKey && !event.ctrlKey && !event.shiftKey && !event.altKey) {
    event.preventDefault();
    send({ method: 'ui/open-link', params: { url: title.href }, id: nextRequestId++ });
  }
}, { signal: listeners.signal });

resizeObserver.observe(root);
send({
  method: 'ui/initialize',
  id: initialiseRequestId,
  params: {
    protocolVersion: '2026-01-26',
    appInfo: { name: 'BoardOil card preview', version: '1.0.0' },
    appCapabilities: { availableDisplayModes: ['inline'] }
  }
});
