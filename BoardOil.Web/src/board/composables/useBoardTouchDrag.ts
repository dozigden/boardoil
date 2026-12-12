import { onBeforeUnmount, shallowRef } from 'vue';
import type { DragPosition } from './useBoardDragAutoScroll';

const holdDurationMs = 350;
const movementTolerancePx = 10;

type TouchDragPreview = {
  cardId: number;
  columnId: number;
  left: number;
  top: number;
  width: number;
};

type Gesture = {
  touchId: number;
  card: HTMLElement;
  cardId: number;
  columnId: number;
  startX: number;
  startY: number;
  x: number;
  y: number;
  left: number;
  top: number;
  phase: 'pending' | 'scrolling' | 'dragging';
  moved: boolean;
};

type DragActions = {
  start: (cardId: number, columnId: number) => boolean;
  updateDropPoint: (position: DragPosition) => void;
  trackAutoScroll: (position: DragPosition) => void;
  stopAutoScroll: () => void;
  drop: () => Promise<void>;
  cancel: () => void;
};

export function useBoardTouchDrag(actions: DragActions) {
  const preview = shallowRef<TouchDragPreview | null>(null);
  let gesture: Gesture | null = null;
  let holdTimer = 0;

  function onTouchStart(event: TouchEvent) {
    if (event.touches.length !== 1) {
      cancelGesture();
      return;
    }

    const touch = event.changedTouches[0];
    const target = event.target instanceof Element ? event.target : null;
    const card = target?.closest<HTMLElement>('[data-card-id][draggable="true"]');
    const column = card?.closest<HTMLElement>('[data-drop-column-id]');
    if (!touch || !card || !column) return;

    cancelGesture();
    gesture = {
      touchId: touch.identifier,
      card,
      cardId: Number(card.dataset.cardId),
      columnId: Number(column.dataset.dropColumnId),
      startX: touch.clientX,
      startY: touch.clientY,
      x: touch.clientX,
      y: touch.clientY,
      left: 0,
      top: 0,
      phase: 'pending',
      moved: false
    };
    holdTimer = window.setTimeout(liftCard, holdDurationMs);
  }

  function liftCard() {
    const current = gesture;
    if (!current || current.phase !== 'pending' || !current.card.isConnected
      || !actions.start(current.cardId, current.columnId)) return;

    const rect = current.card.getBoundingClientRect();
    current.phase = 'dragging';
    current.left = rect.left;
    current.top = rect.top;
    preview.value = {
      cardId: current.cardId,
      columnId: current.columnId,
      left: rect.left,
      top: rect.top,
      width: rect.width
    };
  }

  function onTouchMove(event: TouchEvent) {
    const current = gesture;
    if (!current) return;
    if (event.touches.length !== 1) {
      cancelGesture();
      return;
    }

    const touch = event.touches[0];
    if (!touch || touch.identifier !== current.touchId) return;

    current.x = touch.clientX;
    current.y = touch.clientY;
    current.moved ||= Math.hypot(current.x - current.startX, current.y - current.startY) > movementTolerancePx;
    if (current.phase === 'pending' && (current.moved || !event.cancelable)) {
      window.clearTimeout(holdTimer);
      current.phase = 'scrolling';
    }

    if (current.phase !== 'dragging') return;
    if (!event.cancelable) {
      cancelGesture();
      return;
    }

    // Preserve native scrolling until the hold takes ownership of the gesture.
    event.preventDefault();
    const liftedCard = preview.value;
    if (!current.moved || !liftedCard) return;

    preview.value = {
      ...liftedCard,
      left: current.left + current.x - current.startX,
      top: current.top + current.y - current.startY
    };
    actions.updateDropPoint(current);
    actions.trackAutoScroll(current);
  }

  function onTouchEnd(event: TouchEvent) {
    const current = gesture;
    if (!current) return;
    const touch = Array.from(event.changedTouches).find(item => item.identifier === current.touchId);
    if (!touch) return;

    if (current.phase !== 'pending' && event.cancelable) event.preventDefault();
    clearGesture();

    if (current.phase !== 'dragging') return;
    if (!current.moved || !current.card.isConnected) {
      actions.cancel();
      return;
    }

    current.x = touch.clientX;
    current.y = touch.clientY;
    actions.updateDropPoint(current);
    void actions.drop();
  }

  function clearGesture() {
    window.clearTimeout(holdTimer);
    actions.stopAutoScroll();
    gesture = null;
    preview.value = null;
  }

  function cancelGesture() {
    const wasDragging = gesture?.phase === 'dragging';
    clearGesture();
    if (wasDragging) actions.cancel();
  }

  function onContextMenu(event: MouseEvent) {
    if (gesture && gesture.phase !== 'scrolling') event.preventDefault();
  }

  function onNativeDragStart(event: DragEvent) {
    if (!gesture) return;
    event.preventDefault();
    event.stopPropagation();
  }

  onBeforeUnmount(cancelGesture);
  return { preview, onTouchStart, onTouchMove, onTouchEnd, cancelGesture, onContextMenu, onNativeDragStart };
}
