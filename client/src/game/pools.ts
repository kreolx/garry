export interface Poolable {
  active: boolean;
}

export class ObjectPool<T extends Poolable> {
  private readonly free: T[] = [];
  private readonly inUse = new Set<T>();
  private readonly factory: () => T;
  private readonly onAcquire?: (item: T) => void;
  private readonly onRelease?: (item: T) => void;

  constructor(
    factory: () => T,
    initialSize = 0,
    onAcquire?: (item: T) => void,
    onRelease?: (item: T) => void,
  ) {
    this.factory = factory;
    this.onAcquire = onAcquire;
    this.onRelease = onRelease;
    for (let i = 0; i < initialSize; i += 1) {
      const item = factory();
      item.active = false;
      this.free.push(item);
    }
  }

  get activeCount(): number {
    return this.inUse.size;
  }

  get freeCount(): number {
    return this.free.length;
  }

  acquire(): T {
    const item = this.free.pop() ?? this.factory();
    item.active = true;
    this.inUse.add(item);
    this.onAcquire?.(item);
    return item;
  }

  release(item: T): void {
    if (!this.inUse.delete(item)) return;
    item.active = false;
    this.onRelease?.(item);
    this.free.push(item);
  }

  releaseWhere(predicate: (item: T) => boolean): void {
    for (const item of Array.from(this.inUse)) {
      if (predicate(item)) this.release(item);
    }
  }

  forEachActive(callback: (item: T) => void): void {
    this.inUse.forEach(callback);
  }

  releaseAll(): void {
    for (const item of Array.from(this.inUse)) {
      this.release(item);
    }
  }

  clear(dispose?: (item: T) => void): void {
    this.releaseAll();
    if (dispose) {
      for (const item of this.free) dispose(item);
    }
    this.free.length = 0;
  }
}
