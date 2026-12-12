import { ref, type ComputedRef, type Ref } from 'vue';
import type { BoardColumn } from '../../shared/types/boardTypes';

type MoveCardOperation = (cardId: number, targetColumnId: number, targetCardId: number | null) => Promise<void>;
type DropSelectedCardsOperation = (targetColumnId: number, targetCardId: number | null) => Promise<boolean>;
type CrossColumnDropCallback = (cardId: number, fromColumnId: number, toColumnId: number) => void;

type DropIndicator = 'none' | 'before' | 'after';

export function useBoardCardDragDrop(
  filteredColumns: ComputedRef<BoardColumn[]>,
  isCardSelectionMode: Ref<boolean>,
  selectedCardIds: Ref<number[]>,
  moveCard: MoveCardOperation,
  dropSelectedCards: DropSelectedCardsOperation,
  onCrossColumnDrop?: CrossColumnDropCallback
) {
  const draggingCardId = ref<number | null>(null);
  const draggingFromColumnId = ref<number | null>(null);
  const activeDropPoint = ref<{ columnId: number; targetCardId: number | null } | null>(null);

  function onCardDragStart(cardId: number, fromColumnId: number) {
    if (isCardSelectionMode.value && !selectedCardIds.value.includes(cardId)) {
      return;
    }

    draggingCardId.value = cardId;
    draggingFromColumnId.value = fromColumnId;
    activeDropPoint.value = null;
  }

  function onCardDragEnd() {
    clearDragInteraction();
  }

  function onCardDragOver(columnId: number, cardId: number, event: DragEvent) {
    if (draggingCardId.value === null) {
      return;
    }

    if (!isCardSelectionMode.value && cardId === draggingCardId.value) {
      return;
    }

    const targetCardId = resolveDropTargetCardId(columnId, cardId, event);
    if (targetCardId === undefined) {
      return;
    }

    setDropPoint(columnId, targetCardId);
  }

  async function onCardDrop(columnId: number, cardId: number, event: DragEvent) {
    if (draggingCardId.value === null) {
      return;
    }

    onCardDragOver(columnId, cardId, event);
    const targetCardId = activeDropPoint.value?.columnId === columnId
      ? activeDropPoint.value.targetCardId
      : cardId;
    await dropAt(columnId, targetCardId);
  }

  function onColumnTailDragOver(columnId: number) {
    if (draggingCardId.value === null) {
      return;
    }

    setDropPoint(columnId, null);
  }

  async function onColumnTailDrop(columnId: number) {
    if (draggingCardId.value === null) {
      return;
    }

    await dropAt(columnId, null);
  }

  function handleColumnDragOver(columnId: number, event: DragEvent) {
    if (draggingCardId.value === null) {
      return;
    }

    const column = event.currentTarget;
    if (!(column instanceof HTMLElement)) return;

    const targetCardId = resolveColumnDropTargetCardId(column, event.clientY);
    setDropPoint(columnId, targetCardId);
  }

  async function handleColumnDrop(columnId: number) {
    if (draggingCardId.value === null) {
      return;
    }

    const targetCardId = activeDropPoint.value?.columnId === columnId
      ? activeDropPoint.value.targetCardId
      : null;
    await dropAt(columnId, targetCardId);
  }

  function updateDropPointAt(column: HTMLElement | null, clientY: number) {
    if (column) {
      setDropPoint(Number(column.dataset.dropColumnId), resolveColumnDropTargetCardId(column, clientY));
    } else {
      activeDropPoint.value = null;
    }
  }

  async function dropAtActivePoint() {
    const point = activeDropPoint.value;
    if (point) {
      await dropAt(point.columnId, point.targetCardId);
    } else {
      clearDragInteraction();
    }
  }

  function setDropPoint(columnId: number, targetCardId: number | null) {
    if (draggingCardId.value === null) {
      return;
    }

    if (!isCardSelectionMode.value && targetCardId === draggingCardId.value) {
      return;
    }

    activeDropPoint.value = { columnId, targetCardId };
  }

  function isDropPoint(columnId: number, targetCardId: number | null) {
    return activeDropPoint.value?.columnId === columnId && activeDropPoint.value.targetCardId === targetCardId;
  }

  function isDropAtColumnStart(columnId: number) {
    const firstCardId = getFirstVisibleCardId(columnId);
    if (firstCardId === null) {
      return false;
    }

    return activeDropPoint.value?.columnId === columnId
      && activeDropPoint.value.targetCardId === firstCardId;
  }

  function resolveCardDropIndicator(columnId: number, cardId: number): DropIndicator {
    if (draggingCardId.value === null || (!isCardSelectionMode.value && cardId === draggingCardId.value)) {
      return 'none';
    }

    const targetCardId = activeDropPoint.value?.columnId === columnId
      ? activeDropPoint.value.targetCardId
      : undefined;
    if (targetCardId === undefined) {
      return 'none';
    }

    if (targetCardId === cardId) {
      return 'before';
    }

    const nextCardId = getNextVisibleCardId(columnId, cardId);
    if (nextCardId === targetCardId || (targetCardId === null && nextCardId === null)) {
      return 'after';
    }

    return 'none';
  }

  function clearDragInteraction() {
    draggingCardId.value = null;
    draggingFromColumnId.value = null;
    activeDropPoint.value = null;
  }

  function resolveDropTargetCardId(columnId: number, cardId: number, event: DragEvent): number | null | undefined {
    const currentTarget = event.currentTarget;
    if (!(currentTarget instanceof HTMLElement)) {
      return cardId;
    }

    const rect = currentTarget.getBoundingClientRect();
    const dropBeforeCard = event.clientY <= rect.top + (rect.height / 2);
    const candidateTargetCardId = dropBeforeCard
      ? cardId
      : getNextVisibleCardId(columnId, cardId);

    return coerceTargetCardId(columnId, candidateTargetCardId);
  }

  function getNextVisibleCardId(columnId: number, cardId: number): number | null {
    const column = filteredColumns.value.find(x => x.id === columnId);
    if (!column) {
      return null;
    }

    const index = column.cards.findIndex(card => card.id === cardId);
    if (index < 0) {
      return null;
    }

    return column.cards[index + 1]?.id ?? null;
  }

  function getFirstVisibleCardId(columnId: number): number | null {
    const column = filteredColumns.value.find(x => x.id === columnId);
    if (!column) {
      return null;
    }

    const movingCardId = draggingCardId.value;
    for (const card of column.cards) {
      if (card.id !== movingCardId) {
        return card.id;
      }
    }

    return null;
  }

  function coerceTargetCardId(columnId: number, candidateTargetCardId: number | null) {
    const movingCardId = draggingCardId.value;
    if (candidateTargetCardId === null || movingCardId === null || candidateTargetCardId !== movingCardId) {
      return candidateTargetCardId;
    }

    return getNextVisibleCardId(columnId, candidateTargetCardId);
  }

  function resolveColumnDropTargetCardId(column: HTMLElement, clientY: number): number | null {
    const cardElements = column.querySelectorAll<HTMLElement>('[data-card-id]:not([data-removing-card])');
    if (cardElements.length === 0) {
      return null;
    }

    for (const element of cardElements) {
      const cardId = Number.parseInt(element.dataset.cardId ?? '', 10);
      if (!Number.isFinite(cardId) || cardId === draggingCardId.value) {
        continue;
      }

      const rect = element.getBoundingClientRect();
      const midpoint = rect.top + (rect.height / 2);
      if (clientY <= midpoint) {
        return cardId;
      }
    }

    return null;
  }

  async function dropAt(columnId: number, targetCardId: number | null) {
    const movedCardId = draggingCardId.value;
    if (movedCardId === null) {
      return;
    }

    const fromColumnId = draggingFromColumnId.value;
    try {
      if (isCardSelectionMode.value) {
        await dropSelectedCards(columnId, targetCardId);
        return;
      }

      await moveCard(movedCardId, columnId, targetCardId);
      if (fromColumnId !== null && fromColumnId !== columnId) {
        onCrossColumnDrop?.(movedCardId, fromColumnId, columnId);
      }
    } finally {
      clearDragInteraction();
    }
  }

  return {
    draggingCardId,
    activeDropPoint,
    onCardDragStart,
    onCardDragEnd,
    onCardDragOver,
    onCardDrop,
    onColumnTailDragOver,
    onColumnTailDrop,
    handleColumnDragOver,
    handleColumnDrop,
    updateDropPointAt,
    dropAtActivePoint,
    isDropPoint,
    isDropAtColumnStart,
    resolveCardDropIndicator,
    clearDragInteraction
  };
}
