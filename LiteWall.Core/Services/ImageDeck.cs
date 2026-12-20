using System.IO;

namespace LiteWall.Services;

/// <summary>
/// Zero-LINQ shuffled/sequential image deck to keep System.Linq.dll out of the daemon.
/// </summary>
public sealed class ImageDeck
{
    private readonly Func<string, bool> _existsPredicate;
    private readonly Random _random;
    private List<string> _sourceImages = new();
    private Models.PlaybackOrder _order = Models.PlaybackOrder.ShuffleNoRepeat;
    private Queue<string> _bag = new();

    public string? LastShown { get; private set; }

    public ImageDeck(Func<string, bool>? existsPredicate = null, Random? random = null)
    {
        _existsPredicate = existsPredicate ?? File.Exists;
        _random = random ?? Random.Shared;
    }

    public void Configure(IEnumerable<string> images, bool shuffle, string? lastShown = null)
    {
        Configure(
            images,
            shuffle ? Models.PlaybackOrder.ShuffleNoRepeat : Models.PlaybackOrder.Sequential,
            lastShown);
    }

    public void Configure(IEnumerable<string> images, Models.PlaybackOrder order, string? lastShown = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (var p in images)
        {
            if (!string.IsNullOrWhiteSpace(p) && seen.Add(p))
            {
                list.Add(p);
            }
        }

        bool changedList = list.Count != _sourceImages.Count;
        if (!changedList)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (!string.Equals(list[i], _sourceImages[i], StringComparison.OrdinalIgnoreCase))
                {
                    changedList = true;
                    break;
                }
            }
        }

        bool changedOrder = _order != order;

        _sourceImages = list;
        _order = order;

        if (lastShown != null)
        {
            LastShown = lastShown;
        }

        if (changedList || changedOrder)
        {
            _bag.Clear();
        }
    }

    public string? Next()
    {
        var valid = new List<string>(_sourceImages.Count);
        foreach (var p in _sourceImages)
        {
            if (_existsPredicate(p))
            {
                valid.Add(p);
            }
        }

        if (valid.Count == 0)
        {
            _bag.Clear();
            return null;
        }

        if (valid.Count == 1)
        {
            LastShown = valid[0];
            return valid[0];
        }

        switch (_order)
        {
            case Models.PlaybackOrder.ShuffleNoRepeat:
            {
                if (_bag.Count > 0)
                {
                    var validSet = new HashSet<string>(valid, StringComparer.OrdinalIgnoreCase);
                    var filtered = new Queue<string>(_bag.Count);
                    foreach (var item in _bag)
                    {
                        if (validSet.Contains(item))
                        {
                            filtered.Enqueue(item);
                        }
                    }
                    _bag = filtered;
                }

                if (_bag.Count == 0)
                {
                    RefillShuffledBag(valid);
                }

                var next = _bag.Dequeue();
                LastShown = next;
                return next;
            }

            case Models.PlaybackOrder.TrueRandom:
            {
                var candidates = new List<string>(valid.Count);
                if (LastShown != null)
                {
                    foreach (var p in valid)
                    {
                        if (!string.Equals(p, LastShown, StringComparison.OrdinalIgnoreCase))
                        {
                            candidates.Add(p);
                        }
                    }
                }

                if (candidates.Count == 0)
                {
                    candidates = valid;
                }

                var next = candidates[_random.Next(candidates.Count)];
                LastShown = next;
                return next;
            }

            case Models.PlaybackOrder.Sequential:
            default:
            {
                int currentIdx = -1;
                if (LastShown != null)
                {
                    for (int i = 0; i < valid.Count; i++)
                    {
                        if (string.Equals(valid[i], LastShown, StringComparison.OrdinalIgnoreCase))
                        {
                            currentIdx = i;
                            break;
                        }
                    }
                }

                int nextIdx = currentIdx >= 0 ? (currentIdx + 1) % valid.Count : 0;
                var next = valid[nextIdx];
                LastShown = next;
                return next;
            }
        }
    }

    private void RefillShuffledBag(List<string> valid)
    {
        var shuffled = new List<string>(valid);
        for (int i = shuffled.Count - 1; i > 0; i--)
        {
            int j = _random.Next(i + 1);
            (shuffled[i], shuffled[j]) = (shuffled[j], shuffled[i]);
        }

        if (shuffled.Count >= 2 &&
            LastShown != null &&
            string.Equals(shuffled[0], LastShown, StringComparison.OrdinalIgnoreCase))
        {
            int swapIndex = _random.Next(1, shuffled.Count);
            (shuffled[0], shuffled[swapIndex]) = (shuffled[swapIndex], shuffled[0]);
        }

        _bag = new Queue<string>(shuffled);
    }
}
