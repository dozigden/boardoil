import { onBeforeUnmount, type Ref } from 'vue';

const edgeZonePx = 64;
const minEdgeSpeed = 240;
const maxEdgeSpeed = 1100;
const maxFrameMs = 32;

export type DragPosition = { x: number; y: number };

export function findDropColumn(board: HTMLElement | null, { x, y }: DragPosition) {
  const column = document.elementFromPoint(x, y)?.closest<HTMLElement>('[data-drop-column-id]') ?? null;
  return column && board?.contains(column) ? column : null;
}

export function useBoardDragAutoScroll(board: Ref<HTMLElement | null>, onScroll: (position: DragPosition) => void) {
  let position: DragPosition | null = null;
  let scrollFrame = 0;
  let previousFrameTime: number | null = null;

  function track({ x, y }: DragPosition) {
    position = { x, y };
    if (!scrollFrame) scrollFrame = requestAnimationFrame(scrollNearEdge);
  }

  function stop() {
    cancelAnimationFrame(scrollFrame);
    scrollFrame = 0;
    previousFrameTime = null;
    position = null;
  }

  function scrollNearEdge(time: number) {
    const container = board.value;
    const point = position;
    scrollFrame = 0;
    if (!container || !point) return;

    const { left, right, top, bottom } = container.getBoundingClientRect();
    if (point.x < left || point.x > right || point.y < top || point.y > bottom) {
      stop();
      return;
    }

    const seconds = Math.min(maxFrameMs, time - (previousFrameTime ?? time - 16)) / 1000;
    const column = findDropColumn(container, point);
    const list = column?.querySelector<HTMLElement>('[data-column-id]');
    const previousLeft = container.scrollLeft;
    const previousTop = list?.scrollTop;
    const horizontalSpeed = edgeSpeed(point.x, left, right);
    if (horizontalSpeed) container.scrollLeft += horizontalSpeed * seconds;
    if (list && list.scrollHeight > list.clientHeight) {
      const bounds = list.getBoundingClientRect();
      const verticalSpeed = edgeSpeed(point.y, Math.max(top, bounds.top), Math.min(bottom, bounds.bottom));
      if (verticalSpeed) list.scrollTop += verticalSpeed * seconds;
    }

    if (container.scrollLeft === previousLeft && list?.scrollTop === previousTop) {
      previousFrameTime = null;
      return;
    }

    onScroll(point);
    previousFrameTime = time;
    scrollFrame = requestAnimationFrame(scrollNearEdge);
  }

  onBeforeUnmount(stop);
  return { track, stop };
}

function edgeSpeed(position: number, start: number, end: number) {
  const startDistance = position - start;
  const endDistance = end - position;
  const distance = Math.min(startDistance, endDistance);
  const zone = Math.min(edgeZonePx, (end - start) / 2);
  if (distance < 0 || distance >= zone) return 0;

  const speed = minEdgeSpeed + (maxEdgeSpeed - minEdgeSpeed) * (1 - distance / zone);
  return startDistance < endDistance ? -speed : speed;
}
