using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using OneRender.Painting;

namespace OneRender.Image;

// Many pictures at once, for a host that knows which ones it is about to draw.
public sealed partial class ImageStore
{
    /// <summary>
    /// <see cref="Resolve(ImageHandle)"/> for a set of handles, decoding several pictures at once. The call blocks until all are done. It
    /// may be made from any thread, also while other threads resolve handles and while the page is laid out. When every picture is already
    /// held it allocates nothing and starts no thread.
    /// </summary>
    /// <param name="handles">The handles. The same handle may appear more than once.</param>
    /// <param name="images">Receives in place <c>i</c> what <see cref="Resolve(ImageHandle)"/> gives for <c>handles[i]</c>, null included. At
    /// least as long as <paramref name="handles"/>; places past that are left as they are.</param>
    /// <param name="maxDegreeOfParallelism">The most pictures decoded at the same time by this call. With 1, and on a platform without
    /// threads, the calling thread takes them one after another (the decoder of one large picture may still use several threads, as with
    /// <see cref="Resolve(ImageHandle)"/>). The frames of one animation are always decoded one after another. Pictures also
    /// take turns when their decoding together would go past <see cref="MaxDecodedBytes"/>.</param>
    /// <param name="cancellationToken">Cancels the call. <paramref name="images"/> then holds, for each handle, either its finished picture or
    /// null; what was decoded stays in the store, so asking again goes on from there.</param>
    /// <remarks><paramref name="images"/> holds every picture asked for, also when together they are more than
    /// <see cref="MaxDecodedBytes"/> and the store has already dropped some of them: the limit is on what the store keeps and decodes at
    /// once, not on what a caller holds. To bound that, ask for the pictures in groups.</remarks>
    /// <exception cref="ArgumentException"><paramref name="images"/> is shorter than <paramref name="handles"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDegreeOfParallelism"/> is less than 1.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public void ResolveAll(ReadOnlySpan<ImageHandle> handles, Span<RgbaImage?> images, int maxDegreeOfParallelism, CancellationToken cancellationToken = default)
    {
        if (images.Length < handles.Length)
        {
            throw new ArgumentException("There are fewer places for images than handles.", nameof(images));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(maxDegreeOfParallelism, 1);
        images[..handles.Length].Clear();
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (TakeHeld(handles, images))
            {
                DecodeRest(handles, images, maxDegreeOfParallelism, cancellationToken);
            }
        }
        finally
        {
            Report(); // once, on the caller's thread: a host is not called back from the decoding threads
        }
    }

    // Fills in what needs no decoding; true when something is left.
    private bool TakeHeld(ReadOnlySpan<ImageHandle> handles, Span<RgbaImage?> images)
    {
        bool left = false;
        lock (_gate)
        {
            for (int i = 0; i < handles.Length; i++)
            {
                int index = handles[i].Value;
                if ((uint)index >= (uint)_images.Count)
                {
                    continue;
                }

                if (!_sources.TryGetValue(index, out Source? source))
                {
                    images[i] = _images[index];
                }
                else if (!source.Refused)
                {
                    images[i] = Held(index, source);
                    left |= images[i] is null && !source.Failed;
                }
            }
        }

        return left;
    }

    private void DecodeRest(ReadOnlySpan<ImageHandle> handles, Span<RgbaImage?> images, int degree, CancellationToken cancellationToken)
    {
        // One job for each picture, with the places that ask for it: all frames of an animation are one, taken in the order of their handles.
        List<List<(int Handle, int Place)>> jobs = [];
        lock (_gate)
        {
            Dictionary<object, List<(int, int)>> byPicture = [];
            for (int i = 0; i < handles.Length; i++)
            {
                int index = handles[i].Value;
                if (images[i] is not null || !_sources.TryGetValue(index, out Source? source) || source.Refused || source.Failed)
                {
                    continue;
                }

                object key = (object?)source.Owner ?? source;
                if (!byPicture.TryGetValue(key, out List<(int, int)>? job))
                {
                    byPicture.Add(key, job = []);
                    jobs.Add(job!);
                }

                job.Add((index, i));
            }
        }

        var decoded = new RgbaImage?[handles.Length];
        try
        {
            Run(jobs, decoded, degree, cancellationToken);
        }
        finally
        {
            for (int i = 0; i < decoded.Length; i++)
            {
                images[i] ??= decoded[i];
            }
        }
    }

    private void Run(List<List<(int Handle, int Place)>> jobs, RgbaImage?[] decoded, int degree, CancellationToken cancellationToken)
    {
        void One(List<(int Handle, int Place)> job)
        {
            job.Sort();
            RgbaImage? last = null;
            for (int i = 0; i < job.Count; i++)
            {
                if (i == 0 || job[i].Handle != job[i - 1].Handle)
                {
                    last = ResolveShared(new ImageHandle(job[i].Handle), cancellationToken, out _);
                }

                decoded[job[i].Place] = last;
            }
        }

        if (degree == 1 || jobs.Count < 2 || OperatingSystem.IsBrowser())
        {
            foreach (List<(int, int)> job in jobs)
            {
                One(job);
            }

            return;
        }

        try
        {
            Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = cancellationToken }, One);
        }
        catch (AggregateException e)
        {
            ExceptionDispatchInfo.Capture(e.InnerExceptions[0]).Throw(); // what one thread would have thrown
        }
    }
}
