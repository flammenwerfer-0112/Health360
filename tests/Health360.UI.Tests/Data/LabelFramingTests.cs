using Health360.UI.Data;

namespace Health360.UI.Tests.Data;

/// <summary>The in-app label camera's guide, the part of a frame its preview shows, and the turn that makes a frame upright.</summary>
public sealed class LabelFramingTests
{
    [Fact]
    public void The_guide_is_the_preview_inset_by_a_share_of_its_shorter_side()
    {
        var guide = LabelFraming.Guide(400, 600);

        Assert.Equal(new FrameRect(32, 32, 336, 536), guide);
        Assert.Equal(new FrameRect(48, 48, 704, 504), LabelFraming.Guide(800, 600));
    }

    [Theory]
    [InlineData(0, 600)]
    [InlineData(400, 0)]
    [InlineData(-1, 600)]
    [InlineData(double.NaN, 600)]
    public void An_empty_preview_has_no_guide(double width, double height) =>
        Assert.Equal(default, LabelFraming.Guide(width, height));

    [Fact]
    public void A_tall_preview_of_a_wider_frame_shows_its_middle_columns()
    {
        // An upright 1080 × 1920 frame in a preview that is 1:2: the sides overflow and are cut off.
        Assert.Equal((60, 0, 960, 1920), LabelFraming.Visible(1080, 1920, 400, 800));
    }

    [Fact]
    public void A_wide_preview_of_a_taller_frame_shows_its_middle_rows()
    {
        // A 1920 × 1080 webcam frame in a 2:1 window: the top and bottom overflow.
        Assert.Equal((0, 60, 1920, 960), LabelFraming.Visible(1920, 1080, 1000, 500));
    }

    [Fact]
    public void A_preview_of_the_frames_shape_shows_all_of_it()
    {
        Assert.Equal((0, 0, 1920, 1080), LabelFraming.Visible(1920, 1080, 640, 360));
    }

    [Theory]
    [InlineData(0, 800)]
    [InlineData(400, -1)]
    [InlineData(double.NaN, 800)]
    [InlineData(double.PositiveInfinity, 800)]
    public void Without_a_preview_size_the_whole_frame_is_kept(double width, double height) =>
        Assert.Equal((0, 0, 1080, 1920), LabelFraming.Visible(1080, 1920, width, height));

    [Fact]
    public void An_extreme_preview_still_keeps_at_least_a_pixel_inside_the_frame()
    {
        var (x, y, width, height) = LabelFraming.Visible(10, 10, 1, 100_000);

        Assert.Equal((1, 10), (width, height));
        Assert.InRange(x, 0, 9);
        Assert.Equal(0, y);
    }

    [Fact]
    public void A_frame_is_scaled_down_only_when_its_longer_side_is_over_the_limit()
    {
        Assert.Equal((960, 1920), LabelFraming.Fit(960, 1920, 2048));
        Assert.Equal((1024, 2048), LabelFraming.Fit(1920, 3840, 2048));
        Assert.Equal((2048, 1152), LabelFraming.Fit(3840, 2160, 2048));
    }

    [Theory]
    [InlineData(90, 0, false, 90)] // a phone held upright: the usual rear sensor is mounted sideways
    [InlineData(90, 90, false, 0)] // turned to landscape
    [InlineData(90, 270, false, 180)]
    [InlineData(270, 0, true, 270)] // the usual front sensor
    [InlineData(270, 90, true, 0)]
    [InlineData(0, 0, false, 0)]
    public void An_android_frame_is_turned_as_the_preview_shows_it(int sensor, int display, bool front, int expected) =>
        Assert.Equal(expected, LabelFraming.UprightTurn(sensor, display, front));

    [Fact]
    public void A_shot_never_shows_its_photo_in_text()
    {
        var shot = LabelShot.Taken([1, 2, 3]);

        Assert.Equal("LabelShot { Status = Taken }", shot.ToString());
        Assert.Throws<ArgumentNullException>(() => LabelShot.Taken(null!));
    }
}
