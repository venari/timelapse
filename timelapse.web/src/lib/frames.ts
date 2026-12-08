/** Index of the time in a sorted list closest to `t` (0 for an empty list). */
export function nearestIndex(sortedTimes: number[], t: number): number {
  let lo = 0;
  let hi = sortedTimes.length - 1;
  if (hi < 0) return 0;
  while (lo < hi) {
    const mid = (lo + hi) >> 1;
    if (sortedTimes[mid] < t) lo = mid + 1;
    else hi = mid;
  }
  return lo > 0 && t - sortedTimes[lo - 1] <= sortedTimes[lo] - t ? lo - 1 : lo;
}
