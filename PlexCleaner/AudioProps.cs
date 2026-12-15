namespace PlexCleaner;

public class AudioProps(MediaProps mediaProps) : TrackProps(TrackType.Audio, mediaProps)
{
    // Number of channels, 0 when unknown
    public int Channels { get; set; }

    // Required
    // Format = track.Codec;
    // Codec = track.Properties.CodecId;
    public override bool Create(MkvToolJsonSchema.Track track)
    {
        Channels = track.Properties.AudioChannels;
        return base.Create(track);
    }

    // Required
    // Format = track.CodecName;
    // Codec = track.CodecLongName;
    public override bool Create(FfMpegToolJsonSchema.Track track)
    {
        Channels = track.Channels;
        return base.Create(track);
    }

    // Required
    // Format = track.Format;
    // Codec = track.CodecId;
    public override bool Create(MediaInfoToolJsonSchema.Track track) => base.Create(track);
}
