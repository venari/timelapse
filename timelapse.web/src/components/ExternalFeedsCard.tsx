import { Link } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { formatDistanceToNow } from 'date-fns';
import { Loader2, Plus, Rss } from 'lucide-react';
import { api, errorMessage } from '@/api/client';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import type { ExternalFeed } from '@/types';

// A team's external imagery feeds, on its team page.
export function ExternalFeedsCard({ teamId, canAdd }: { teamId: number; canAdd: boolean }) {
  const { data: feeds, isLoading, error } = useQuery({
    queryKey: ['externalFeeds', teamId],
    queryFn: () => api.getExternalFeeds(teamId),
  });

  // Nothing to show someone who can't add one.
  if (!canAdd && !isLoading && (feeds?.length ?? 0) === 0) return null;

  return (
    <Card>
      <CardHeader className="flex flex-row items-start justify-between gap-4 space-y-0">
        <div className="space-y-1.5">
          <CardTitle className="flex items-center gap-2">
            <Rss className="h-5 w-5" />
            External feeds
          </CardTitle>
          <CardDescription>
            Photos fetched on a schedule from somewhere else - a webcam, another camera's snapshot URL. Each feed is a camera of this team.
          </CardDescription>
        </div>
        {canAdd && (
          <Button asChild variant="outline" size="sm">
            <Link to={`/team/${teamId}/feeds/new`}>
              <Plus className="h-4 w-4 mr-1" />
              Add feed
            </Link>
          </Button>
        )}
      </CardHeader>
      <CardContent>
        {isLoading ? (
          <Loader2 className="h-5 w-5 animate-spin text-primary" />
        ) : error ? (
          <p className="text-sm text-destructive">{errorMessage(error)}</p>
        ) : feeds && feeds.length > 0 ? (
          <table className="w-full text-sm">
            <tbody>
              {feeds.map((f) => (
                <tr key={f.id} className="border-b last:border-0">
                  <td className="py-2 pr-4">
                    <Link to={`/team/${teamId}/feeds/${f.id}`} className="font-medium hover:underline">
                      {f.name}
                    </Link>
                    <div className="text-xs text-muted-foreground">{f.sourceName}</div>
                  </td>
                  <td className="py-2 pr-4">
                    <FeedBadge feed={f} />
                  </td>
                  <td className="py-2 pr-4 text-muted-foreground whitespace-nowrap">
                    {f.lastImageAt ? <>New photo {formatDistanceToNow(new Date(f.lastImageAt), { addSuffix: true })}</> : 'No photos yet'}
                  </td>
                  <td className="py-2 text-right">
                    <Link to={`/device/${f.deviceId}`} className="text-primary hover:underline">
                      Photos
                    </Link>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        ) : (
          <p className="text-sm text-muted-foreground">None yet.</p>
        )}
      </CardContent>
    </Card>
  );
}

export function FeedBadge({ feed }: { feed: ExternalFeed }) {
  if (feed.retired) return <Badge variant="outline">Retired</Badge>;
  if (!feed.enabled) return <Badge variant="outline">Paused</Badge>;
  if (feed.lastError) return <Badge variant="destructive" title={feed.lastError}>Failing</Badge>;
  if (feed.lastSuccessAt) return <Badge className="bg-green-600 hover:bg-green-600">Working</Badge>;
  return <Badge variant="secondary">Starting</Badge>;
}
