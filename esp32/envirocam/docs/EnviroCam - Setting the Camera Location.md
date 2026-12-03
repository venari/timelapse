# EnviroCam: Setting the Camera Location

Dec 2, 2026 · @Leigh

Record where each camera is installed while you are standing next to it. Your phone's GPS gives the position, and you add which way the camera faces on the website afterwards.

## Why it matters

The camera uses its location to work out local sunrise and sunset, which decides when it switches to night exposure. Without one, it assumes Wellington.

The website uses the location, heading and pitch to show the camera on the map with its field of view. It also keeps a history, so photos can be tied to where the camera was at the time.

## Steps on site

Copy your phone's position from the website first, then paste it into the camera's setup page. The camera's own page can't read your phone's GPS, because phones only share location with secure (https) pages.

1. **Open the locate page before joining the camera.** While your phone still has internet, open **https://timelapse-dev.azurewebsites.net/locate** in Safari or Chrome and allow location access. (The camera's setup page shows this address for whichever server the camera uses.)
2. **Stand at the camera and wait for a good fix.** The page shows the coordinates and an accuracy figure. Wait until it reads about **±10 m** or better and turns green; this usually takes under a minute outdoors.
3. **Tap Copy.** The coordinates are now on your clipboard.
4. **Power the camera on and join its network.** Join **EnviroCam-** followed by its serial number (password **envirocam**), then open **http://192.168.4.1**. The setup page is open for 10 minutes.
5. **Paste and save.** In the **Camera location** section, paste into the coordinates box and tap **Save pasted location**. You should see “Location saved: …”. If a location was already saved, confirm you want to replace it.

No internet on site? Open your maps app, drop a pin where the camera is, copy the pin's coordinates and paste them in step 5. The box accepts latitude then longitude, separated by a comma or a space, for example **-41.2865, 174.7762**.

The camera sends the position with its next upload. It then shows on its edit page on the website under **Recently Reported Locations**.

## On the website

The position the camera reports isn't its official location until you confirm it on the website, along with which way it faces. Do this after the camera's first upload; it takes a couple of minutes.

1. Open the camera's **Edit** page and scroll to **Location**.
2. Under **Recently Reported Locations**, tap the most recent entry. This fills in Latitude and Longitude. Positions reported in the last 3 days also show as blue dots on the map, and you can tap the map to place it by hand instead.
3. Turn on **New Location** if the camera has been installed somewhere new. This keeps the old location in the history; leave it off to correct the current one.
4. Fill in the rest:

| Field | What to enter |
| --- | --- |
| Location Description | Required. A short name for the spot, such as “North fence, facing stream” |
| Heading | The compass direction the camera faces, in degrees: 0 north, 90 east, 180 south, 270 west |
| Pitch | How far the camera tilts from level, in degrees |
| Height (mm) | Height of the lens above the ground, in millimetres |

5. Check the cone drawn on the map points where the camera is looking, then tap **Save**.

## Troubleshooting

Most problems come from opening the locate page too late, or from coordinates in the wrong order.

| What you see | Likely cause | What to do |
| --- | --- | --- |
| “Use this phone's location” says the phone won't share its location | Expected: the camera's page isn't https | Use the locate page (steps 1–3) or a maps app pin, and paste |
| The locate page won't load | Your phone is already joined to the camera's network, which has no internet | Leave the camera's network, open the locate page, copy, then rejoin |
| Accuracy stays above ±10 m | Indoors, under cover, or GPS still settling | Step into the open and wait a little longer; ±20 m is still fine for sunrise and sunset |
| “That doesn't look like a valid latitude, longitude” | Coordinates pasted longitude first, or something else on the clipboard | Paste latitude first, for example -41.2865, 174.7762 |
| Nothing under Recently Reported Locations | The camera hasn't uploaded since you saved it, or it was more than 3 days ago | Wait for the next upload, or type the coordinates in (the setup page shows them) |
| Description error when saving on the website | Location Description is required with a position | Enter a short name for the spot |

## Good to know

- **Do it while you're there.** The setup page's location box is the quickest way to record a position, and the camera starts using it for sunrise and sunset straight away.
- **Accuracy.** About ±10 m from a phone is plenty for sunrise and sunset and for the map. Heading and pitch matter more for showing what the camera sees.
- **Camera GPS.** Cameras with a GPS module can also find their own position. This is off by default because it uses battery; turn it on with **Geo Interval (s)** on the website's edit page, for example 86400 for once a day.
- **Moving a camera.** Repeat the steps at the new spot, then save on the website with **New Location** turned on, so the old position stays in the history.
- **Setup window.** The setup network stays open for 10 minutes on each of the first three wakes after a power-on. When you have finished, tap **Finished - close setup** on the page so it doesn't reopen. Power the camera off and on to reopen it.
