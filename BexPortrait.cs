namespace DotaCoach;

// Russian 1080p attribute grid. Verify the larger portrait independently before banning.
static class BexPortrait
{
    private const int Left = 768, Top = 204, Width = 342, Height = 510;

    internal static ReadyPoint? Find(DraftViewport view, DraftPatch tile)
    {
        var grid = AutoAccept.DraftPixels(view, Left, Top, Width, Height);
        return grid is null ? null : Locate(grid, tile);
    }

    internal static ReadyPoint? Locate(byte[] grid, DraftPatch tile)
    {
        if (grid.Length != Width * Height * 4) return null;
        ReadyPoint? found = null;
        double best = .76;
        for (int row = 0; row < 6; row++)
        for (int column = 0; column < 6; column++)
        {
            int x = tile.X + 51 * column, y = tile.Y + 83 * row;
            for (int dy = -3; dy <= 3; dy++)
            for (int dx = -3; dx <= 3; dx++)
            {
                double score = Correlation(grid, Width, x + dx - Left, y + dy - Top, tile);
                if (score <= best) continue;
                best = score;
                found = new(x, y);
            }
        }
        return found;
    }

    internal static bool Selected(DraftViewport view, DraftPatch portrait)
    {
        const int radius = 52, size = 2 * radius + 1;
        var image = AutoAccept.DraftPixels(view, portrait.X - radius, portrait.Y - radius, size, size);
        if (image is null) return false;
        for (int y = radius - 14; y <= radius + 14; y += 2)
        for (int x = radius - 8; x <= radius + 8; x += 2)
            if (Correlation(image, size, x, y, portrait) >= .72) return true;
        return false;
    }

    internal static double Correlation(byte[] image, int width, int x, int y, DraftPatch reference)
    {
        int radius = reference.Radius, size = radius * 2 + 1;
        if (x < radius || y < radius || x + radius >= width || y + radius >= image.Length / (width * 4)) return 0;
        double covariance = 0, varianceA = 0, varianceB = 0;
        for (int channel = 0; channel < 3; channel++)
        {
            double a = 0, b = 0, aa = 0, bb = 0, ab = 0;
            int count = 0;
            for (int j = 0; j < size; j += 3)
            for (int i = 0; i < size; i += 3)
            {
                int first = reference.Pixels[(j * size + i) * 4 + channel];
                int second = image[((y + j - radius) * width + x + i - radius) * 4 + channel];
                a += first;
                b += second;
                aa += first * first;
                bb += second * second;
                ab += first * second;
                count++;
            }
            covariance += ab - a * b / count;
            varianceA += aa - a * a / count;
            varianceB += bb - b * b / count;
        }
        return varianceA > 0 && varianceB > varianceA * .12 ? covariance / Math.Sqrt(varianceA * varianceB) : 0;
    }
}
