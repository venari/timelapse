# EnviroCam: Connecting to an iPhone Hotspot

Dec 2, 2026 · @Leigh

An EnviroCam can upload over your iPhone's Personal Hotspot. You set it up from the camera's own setup page in about five minutes, using only your phone.

## Before you start

Change three things on the iPhone before you power the camera on. The camera only sees networks that are switched on at that moment.

1. Open **Settings → Personal Hotspot** and turn on **Allow Others to Join**.
2. On the same screen, turn on **Maximize Compatibility**. The camera only works on 2.4 GHz, and without this newer iPhones use 5 GHz, which the camera cannot see.
3. Note the **Wi-Fi Password** shown there. iPhone hotspots always have one; the camera will not connect without it.

Your hotspot's name is your iPhone's name, set in **Settings → General → About → Name**. It usually contains a curly apostrophe (’), as in “Alex’s iPhone”. Pick the name from the camera's list (step 5 below) rather than typing it, because a typed straight apostrophe (') will not match.

## Steps

The camera's setup page is open for 10 minutes after each power-on. Have the hotspot password ready before you start.

1. **Power the camera on** (connect the battery, or press reset). It immediately opens its own setup network and scans for nearby networks, so your hotspot must already be on.
2. **Join the camera's network.** On the iPhone, go to **Settings → Wi-Fi** and join **EnviroCam-** followed by the camera's serial number (for example EnviroCam-A1B2C3D4E5F6). The password is **envirocam**. If the iPhone says “No Internet Connection”, stay connected anyway. Your hotspot switches itself off while you are joined; that is expected.
3. **Open the setup page.** In Safari, go to **http://192.168.4.1**. The page shows the camera's live view and a countdown to when the setup window closes.
4. **Set the clock (optional).** Tap **Set clock from this phone** so photos taken before the first upload get the right date and time.
5. **Find your hotspot.** In the WiFi network section, tap **Find networks**. Your phone may drop off the camera's network for a few seconds while it scans. Tap your hotspot in the list: it shows a padlock and “seen earlier”, because the camera saw it before your phone joined. This fills in the name exactly.
6. **Enter the password and save.** Type the hotspot password and tap **Save WiFi**. You should see “Saved - will join …”. If you get a warning that no password was entered, cancel and type it in.
7. **Check WiFi is ticked** under **Uplinks**. If it is not, tick it and tap **Save uplinks**.
8. **Hand the iPhone back to the hotspot.** Go to **Settings → Personal Hotspot** and keep that screen open. When the countdown on the setup page runs out, the camera closes its network and joins your hotspot. It allows up to 45 seconds the first time.

## Checking it worked

Within about a minute of the setup window closing, the Personal Hotspot screen should show one connection. If it does, you're done.

- **On the iPhone:** the Personal Hotspot screen shows the connection, and a green or blue bubble appears behind the clock.
- **On the website:** the camera's page shows a new photo and fresh telemetry within a few minutes. The first upload can take longer if photos have been waiting on the camera.
- **On the camera:** the next time you open the setup page, “Last successful sync” shows a recent time.

## Troubleshooting

Most failures come down to the hotspot not being visible, or the password being wrong or missing.

| What you see | Likely cause | What to do |
| --- | --- | --- |
| Your hotspot is not in the Find networks list | The hotspot was off when the camera powered on, or Maximize Compatibility is off | Turn both on, power the camera off and on, and start again from step 1 |
| The camera never appears as connected on the hotspot | Wrong or missing password, or the iPhone stopped showing the hotspot when the window closed | Re-enter the password, and keep the Personal Hotspot screen open when the window closes |
| No EnviroCam- network to join | The setup window has closed | Power the camera off and on to reopen it |
| The setup page will not load | The iPhone has switched back to mobile data or another network | Check you're still joined to the EnviroCam- network, and type http:// (not https://) |
| The network name on the setup page shows odd characters, such as “Alexâ€™s iPhone” | Older camera firmware | Don't press Save WiFi on that page; ask for the camera's firmware to be updated |
| It worked, then stopped uploading | The hotspot was turned off or the phone went out of range; iOS also turns the hotspot off when nothing has been connected for a while | Turn the hotspot back on and keep the camera in range. The camera keeps trying at each sync, and uses cellular (if fitted) in the meantime |

For technicians: the camera's log records why each failed attempt failed. “NO\_AP\_FOUND” means the name was not seen (wrong name, 5 GHz, or hotspot hidden); “AUTH\_FAIL” or “HANDSHAKE\_TIMEOUT” means a wrong password.

## Good to know

- **Setup window timing.** After a power-on, the setup network opens for 10 minutes on each of the camera's first three wakes, about 30 minutes in all. Tap **Finished - close setup** on the page to end it early; it then stays closed until the camera is next powered off and on. A crash or a firmware update does not reopen it.
- **Changing it later from the website.** The camera's edit page has a **Network** section with the same settings. A change saved there reaches the camera the next time it connects. A change made on the camera's own setup page always replaces what is on the website.
- **Photos are never lost.** If the camera can't connect, it keeps taking photos and stores them, then uploads the backlog once it connects.
- **Cellular fallback.** On cameras with a SIM, cellular is used whenever WiFi fails. Without cellular, a wrong password means nothing uploads until someone fixes it on the setup page.
- **Data use.** Daytime photos are roughly 0.5–0.8 MB each and night photos about 0.2 MB. At one photo every 15 minutes, expect roughly 30–50 MB a day on the iPhone's data plan.
- **Going back.** **Use built-in network** on the setup page returns the camera to the network built into its firmware.
