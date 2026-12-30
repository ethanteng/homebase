import {
  createLocalTracks,
  ExternalE2EEKeyProvider,
  isE2EESupported,
  Room,
  RoomEvent,
  Track,
  VideoPresets,
} from "livekit-client";
import type { LocalTrack, Participant } from "livekit-client";
import EncryptWorker from "livekit-client/e2ee-worker?worker";

/** One person as the video server has them: what they're sending, by the id this Uncloud gave them. */
export interface OnScreen {
  id: string;
  me: boolean;
  speaking: boolean;
  muted: boolean;
  camera: Track | null;
  screen: Track | null;
}

/** Everything the page draws a call from, replaced whole each time any of it changes. */
export interface CallState {
  people: OnScreen[];
  connected: boolean;
  /** The browser wants a press before it plays any sound. */
  silent: boolean;
}

export const canEncrypt = () => isE2EESupported();
/** Whether this browser gives pages the camera at all, which it only does over https or on this computer. */
export const canCapture = () => !!navigator.mediaDevices?.getUserMedia;
export const canShare = () => !!navigator.mediaDevices?.getDisplayMedia;

const camera = { facingMode: "user" as const, resolution: VideoPresets.h720.resolution };

/** The microphone and camera, asked for together, or whichever of them there is. */
export async function openDevices(want: { mic: boolean; camera: boolean }): Promise<LocalTrack[]> {
  const ask = (mic: boolean, video: boolean) => createLocalTracks({ audio: mic, video: video ? camera : false });
  if (!canCapture() || (!want.mic && !want.camera)) return [];
  try {
    return await ask(want.mic, want.camera);
  } catch {
    if (!want.mic || !want.camera) return [];
    // No camera, or no to one of them, isn't no to the other.
    const found = await Promise.all([ask(true, false).catch(() => []), ask(false, true).catch(() => [])]);
    return found.flat();
  }
}

/**
 * One connection to a call, through the video server (docs/calls.md, The shape of it). Everything is encrypted here before
 * it leaves, with a key that came from this Uncloud and that the server is never given.
 */
export class CallRoomConnection {
  private readonly worker = new EncryptWorker();
  private readonly room: Room;
  private readonly keys = new ExternalE2EEKeyProvider();
  private readonly sounds = new Map<Track, HTMLMediaElement>();
  private readonly listeners = new Set<() => void>();
  private inside = false;
  private closed = false;
  state: CallState = { people: [], connected: false, silent: false };

  /** @param dropped Told when the connection is lost for good, which closing it isn't. */
  constructor(private readonly dropped: () => void) {
    this.room = new Room({
      // The size of a tile decides the size of picture that's sent to it, and a size nobody is looking at isn't sent at all.
      adaptiveStream: true,
      dynacast: true,
      videoCaptureDefaults: camera,
      encryption: { keyProvider: this.keys, worker: this.worker },
    });
    const changed = () => this.changed();
    this.room
      .on(RoomEvent.TrackSubscribed, (track) => {
        if (track.kind === Track.Kind.Audio) {
          const sound = track.attach();
          sound.hidden = true;
          document.body.append(sound);
          this.sounds.set(track, sound);
        }
        changed();
      })
      .on(RoomEvent.TrackUnsubscribed, (track) => {
        for (const element of track.detach()) if (element === this.sounds.get(track)) element.remove();
        this.sounds.delete(track);
        changed();
      })
      // Unsubscribed comes while it's still among what they send.
      .on(RoomEvent.TrackUnpublished, changed)
      .on(RoomEvent.LocalTrackPublished, changed)
      .on(RoomEvent.LocalTrackUnpublished, changed)
      .on(RoomEvent.TrackMuted, changed)
      .on(RoomEvent.TrackUnmuted, changed)
      .on(RoomEvent.ParticipantConnected, changed)
      .on(RoomEvent.ParticipantDisconnected, changed)
      .on(RoomEvent.ActiveSpeakersChanged, changed)
      .on(RoomEvent.AudioPlaybackStatusChanged, changed)
      .on(RoomEvent.Reconnecting, changed)
      .on(RoomEvent.Reconnected, changed)
      .on(RoomEvent.ConnectionStateChanged, changed)
      .on(RoomEvent.Disconnected, () => {
        if (this.inside && !this.closed) this.dropped();
      });
  }

  async connect(url: string, pass: string, key: string) {
    await this.keys.setKey(key);
    await this.room.setE2EEEnabled(true);
    await this.room.connect(url, pass);
    this.inside = true;
    this.changed();
  }

  /** Sends what the person was already showing themself, so nothing is asked for twice, but not what they've turned off since. */
  async send(tracks: LocalTrack[], want: { mic: boolean; camera: boolean }) {
    const me = this.room.localParticipant;
    let failed: unknown;
    for (const track of tracks)
      if ((track.kind === Track.Kind.Video ? want.camera : want.mic) && !me.getTrackPublication(track.source))
        try {
          await me.publishTrack(track);
        } catch (failure) {
          // The other is still tried, and nothing is left on that nobody sees.
          track.stop();
          failed ??= failure;
        }
      else track.stop();
    if (failed) throw failed;
  }

  setMic = (on: boolean) => this.room.localParticipant.setMicrophoneEnabled(on);
  setCamera = (on: boolean) => this.room.localParticipant.setCameraEnabled(on);
  setScreen = (on: boolean) => this.room.localParticipant.setScreenShareEnabled(on);
  playSound = () => this.room.startAudio();

  close() {
    if (this.closed) return;
    this.closed = true;
    void this.room.disconnect();
    this.worker.terminate();
    for (const sound of this.sounds.values()) sound.remove();
    this.sounds.clear();
    this.listeners.clear();
  }

  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => void this.listeners.delete(listener);
  };
  current = () => this.state;

  private changed() {
    if (this.closed) return;
    const see = (person: Participant): OnScreen => {
      const seen = (source: Track.Source) => {
        const sent = person.getTrackPublication(source);
        return sent && !sent.isMuted ? (sent.track ?? null) : null;
      };
      return {
        id: person.identity,
        me: person.isLocal,
        speaking: person.isSpeaking,
        muted: !person.isMicrophoneEnabled,
        camera: seen(Track.Source.Camera),
        screen: seen(Track.Source.ScreenShare),
      };
    };
    const others = [...this.room.remoteParticipants.values()].sort((a, b) => (a.joinedAt?.getTime() ?? 0) - (b.joinedAt?.getTime() ?? 0));
    this.state = {
      people: this.inside ? [...others, this.room.localParticipant].map(see) : [],
      connected: this.room.state === "connected",
      silent: !this.room.canPlaybackAudio,
    };
    for (const listener of this.listeners) listener();
  }
}
