// Every word of Chronicle's help: what each page is for, how Chronicle works, and the glossary.
// Static on purpose: help works with no model and no network.

export type PageId = 'events' | 'event' | 'subscribers' | 'login' | 'password' | 'users';

export interface PageHelp {
  name: string;
  /** The small line over the name: where the page sits in the app. */
  eyebrow: string;
  /** What the page is for, in one sentence. */
  lead: string;
  /** What to do here, in order. */
  steps: string[];
  /** What "done" looks like. */
  done?: string;
  notes?: string[];
}

export interface Concept {
  id: string;
  title: string;
  body: string[];
  /** A numbered list after the body, each point a bold lead and its explanation. */
  points?: { lead: string; body: string }[];
}

export interface Term {
  id: string;
  term: string;
  definition: string;
  /** Where in Chronicle you meet it. */
  where: string;
}

export const PAGES: Record<PageId, PageHelp> = {
  events: {
    name: 'Events',
    eyebrow: 'Start Here',
    lead: 'This page lists every event in Chronicle that you can read. Each event has one row.',
    steps: [
      'Search by name, ID or scenario type. To sort, select a column heading. To reverse the order, select the heading again.',
      'Select an event to open its record.',
      'To hide an event from the list, select Archive. To show it again, select Show archived. Then select Restore.'
    ],
    notes: [
      'A row with the mark Execution is the record of one execution of a scenario. The row names that scenario.',
      'Archive only hides an event from this list. Apps can still read the event and publish to it.',
      'Only an event’s Designers can archive or restore it.',
      'When sign-in is on, the list shows only the events you are a member of. Some roles read every event.'
    ]
  },
  event: {
    name: 'Event Record',
    eyebrow: 'Event',
    lead: 'This page shows the record of one event: its five parts and its latest entries.',
    steps: [
      'Read the header. It shows the event ID, the scenario type and the number of entries. It also shows the apps that wrote to the record.',
      'If you can read as more than one audience, use View as to change the audience. The audiences are Participant, Exercise control and Designer.',
      'Select the tile of a part to go to that part. Each tile shows how many items the part holds.',
      'Read the tags on an item. They show the audience when the item is not for participants, and Proposed when an agent or app proposed the item. They also show the app that wrote the item, and the item ID.',
      'Read Latest Entries for the newest changes. Each entry shows what it did, to which item, who made it and when.'
    ],
    notes: [
      'The page updates when apps publish. It highlights new items and entries for a short time.',
      'Live means that the page receives new entries. Reconnecting means that the connection stopped and the page tries to connect again.',
      'For an execution, the Execution of link opens the scenario’s record.',
      'Designers also see Members and a link to the Subscribers page. Use Members to set who reads the event, and as which audience.',
      'An event always keeps at least one Designer.'
    ]
  },
  subscribers: {
    name: 'Subscribers',
    eyebrow: 'Event',
    lead: 'This page shows the apps and agents that read this event, and what they do now.',
    steps: [
      'Use Watch as to select your audience. The page starts as Exercise control.',
      'Each subscriber that has an agent has a card. The card shows the subscription. After a run, the card also shows how many items the subscriber could see and how many were hidden from it. It also shows the size of its context in tokens.',
      'Select Run to run the agent. The output appears while the agent writes it.',
      'When the run ends, the card names what the agent published: the kind of item, the part and the entry number. Select the published item to open the event.',
      'Read Live activity to see what apps report.'
    ],
    notes: [
      'The page lists subscribers without an agent above Live activity. Each has a count of its activities.',
      'An activity with the mark “recorded” is also an entry in the record. The number is the entry number.',
      'Activity is a live feed, not the record. Chronicle keeps recent activity in memory. A restart clears it.',
      'Apps register subscribers through the API, not on this page.',
      'When sign-in is on, only the event’s Designers can list its subscribers and run their agents.'
    ]
  },
  login: {
    name: 'Sign In',
    eyebrow: 'Account',
    lead: 'Sign in with your Chronicle username and password.',
    steps: ['Enter your username and password.', 'Select Sign in.'],
    done: 'Chronicle opens on the page you asked for.',
    notes: [
      'This form is for Local sign-in. With Keycloak, you sign in on the Keycloak page.',
      'After too many failed attempts, Chronicle locks the account for a time. Wait, or ask an Administrator to set a new password.'
    ]
  },
  password: {
    name: 'Change Password',
    eyebrow: 'Account',
    lead: 'Change the password that you use to sign in to Chronicle.',
    steps: ['Enter your current password.', 'Enter the new password twice.', 'Select Change password.'],
    done: 'The page says “Your password is changed.”',
    notes: ['Passwords are for Local sign-in. With Keycloak, change your password in Keycloak.']
  },
  users: {
    name: 'Users',
    eyebrow: 'Admin',
    lead: 'This page lists the users who sign in to this Chronicle with a password.',
    steps: [
      'To add a user, enter a username and a password, then select Add user. The name is optional.',
      'Select a role to give it to a user. Clear the role to remove it.',
      'Select Disable to stop a user from signing in. Disable also signs the user out. Select Enable to let the user sign in again.',
      'Select Set password to give a user a new password. A new password unlocks the user and signs the user out.'
    ],
    notes: [
      'This page is for Administrators when sign-in is Local.',
      'Administrator and Integration read every event as Designer. Range Operator reads every event as Exercise control. Content Developer can start new records.',
      'Chronicle always keeps one enabled Administrator. It refuses a change that would leave none.',
      'Locked out means that the user had too many failed sign-ins. A new password unlocks the user.'
    ]
  }
};

export const CONCEPTS: Concept[] = [
  {
    id: 'record',
    title: 'The Record',
    body: [
      'A Chronicle is one record of one event, from its design to its lessons.',
      'It has five parts. Each part holds items, and an event fills the parts in order.'
    ],
    points: [
      { lead: 'World.', body: 'What the world looks like: organizations, networks, devices, personas and facts.' },
      { lead: 'Intent.', body: 'What the event must achieve and the plan for it: objectives, rules and planned events.' },
      { lead: 'As Built.', body: 'What was built: deployments, what each planned item became, and which app will carry out each planned event.' },
      { lead: 'As Run.', body: 'What happened: milestones, injects delivered, activity and observations.' },
      { lead: 'Lessons.', body: 'What was learned: each objective’s assessment, and what to do next time.' }
    ]
  },
  {
    id: 'history',
    title: 'Entries and History',
    body: [
      'Apps do not edit the record. They publish entries.',
      'An entry adds, revises or retracts one item in one part. It records who made it, when and why.',
      'Chronicle numbers entries in order. It never changes or removes an entry. The history is all the entries.',
      'The five parts show the result of the history: the current items after Chronicle applies every entry.',
      'A retracted item leaves its part. Its entries stay in the history.'
    ]
  },
  {
    id: 'executions',
    title: 'Scenarios and Executions',
    body: [
      'A scenario record holds the plan. An execution record holds one run of it.',
      'You can execute a scenario many times. Each execution has its own record.',
      'An execution record starts as a copy of the scenario’s World and Intent. It also copies the assignments in the scenario’s As Built.',
      'After that, the two records are separate. Later entries to one record do not change the other.'
    ]
  },
  {
    id: 'writers',
    title: 'Who Writes to It',
    body: [
      'Apps publish entries. Mission Control publishes a scenario’s World and Intent. Builders such as GraySpace add As Built. GHOSTS and exercise apps add As Run.',
      'Each entry names its app. It also names the person or agent that made it, when there is one.',
      'A person, a person’s AI agent or an app alone makes an entry. Chronicle marks agent entries “agent” or “AI”.',
      'An item is Stated when a person decided it. An item is Proposed when an agent or app suggested it.'
    ]
  },
  {
    id: 'subscribers',
    title: 'Subscribers and Agents',
    body: [
      'A subscriber is an app or agent that reads an event through its own view. The view is an audience, and the parts and kinds of item the subscriber asked for.',
      'A subscriber can have an agent. A run gives a model the subscriber’s view as text. The run then publishes the model’s output as an entry.',
      'Apps also report their activity when it occurs. Activity is a live feed. Only activity that includes an entry becomes part of the record.'
    ]
  },
  {
    id: 'audiences',
    title: 'Who Sees What',
    body: [
      'Every item has an audience. The audiences have an order. Each audience sees its own items and the items of the audiences below it.',
      'An item with no audience is for exercise control. Thus an item that someone forgot to mark stays hidden from participants.',
      'An item can also name who knows it, such as one persona or organization. Those viewers see the item at any audience.'
    ],
    points: [
      { lead: 'Participant.', body: 'Sees only the items for participants.' },
      { lead: 'Exercise control.', body: 'Also sees material reserved for exercise control, such as the ground truth.' },
      { lead: 'Designer.', body: 'Sees everything, including private design notes.' }
    ]
  },
  {
    id: 'members',
    title: 'Members and Roles',
    body: [
      'When sign-in is on, each event has members. A member’s rung is the highest audience that the member can read as.',
      'You can view an event at your own rung or a lower rung. You cannot view it at a higher rung.',
      'An event’s Designers manage its members and can archive it.',
      'Some roles apply to every event. Administrator and Integration read as Designer. Range Operator reads as Exercise control.',
      'When sign-in is off, Chronicle is open and everyone reads as Designer.'
    ]
  }
];

export const GLOSSARY: Term[] = [
  { id: 'activity', term: 'Activity', definition: 'What an app did, such as an email sent or a page browsed. The app reports it when it occurs. Activity is a live feed, not part of the record.', where: 'The Subscribers page, under Live activity.' },
  { id: 'agent', term: 'Agent', definition: 'An AI model working for a subscriber or a person. It reads a view of the event. Chronicle publishes its output as an entry.', where: 'The Subscribers page, and the “agent” and “AI” marks on an event.' },
  { id: 'archived', term: 'Archived', definition: 'Hidden from the Events list. Apps can still read an archived event and publish to it.', where: 'The Events list.' },
  { id: 'as-built', term: 'As Built', definition: 'The part that holds what was built for the event, and which app will carry out each planned event.', where: 'An event’s parts.' },
  { id: 'as-run', term: 'As Run', definition: 'The part that holds what happened during the event.', where: 'An event’s parts.' },
  { id: 'assignment', term: 'Assignment', definition: 'An app’s statement that it will carry out a planned event. It is proposed, confirmed, or needs approval.', where: 'As Built items.' },
  { id: 'audience', term: 'Audience', definition: 'Who an item is for, and who a reader reads as: Participant, Exercise control or Designer.', where: 'View as on an event, and Watch as on Subscribers.' },
  { id: 'chronicle', term: 'Chronicle', definition: 'One record of one event, built from the entries apps publish. Also the name of this app.', where: 'Everywhere.' },
  { id: 'designer', term: 'Designer', definition: 'The highest audience. A Designer sees every item, manages the event’s members and can archive it.', where: 'View as and Members.' },
  { id: 'entry', term: 'Entry', definition: 'One change to the record. It adds, revises or retracts one item. Chronicle numbers entries and never changes them.', where: 'Latest Entries on an event, and the Entries column.' },
  { id: 'event', term: 'Event', definition: 'What a Chronicle records: a training, an exercise or an experiment.', where: 'The Events list.' },
  { id: 'excon', term: 'Exercise control', definition: 'The people who run the event, also written excon. They see what participants see, and also the material hidden from participants.', where: 'View as and item tags.' },
  { id: 'execution', term: 'Execution', definition: 'One run of a scenario. It has its own record, which starts as a copy of the scenario’s plan.', where: 'The Events list, and Execution of on an event.' },
  { id: 'ground-truth', term: 'Ground truth', definition: 'The true situation in the scenario. Participants do not see it.', where: 'World items marked excon.' },
  { id: 'history', term: 'History', definition: 'Every entry in a record, in order. Chronicle builds the parts from it.', where: 'Latest Entries on an event.' },
  { id: 'intent', term: 'Intent', definition: 'The part that holds what the event must achieve and the plan for it.', where: 'An event’s parts.' },
  { id: 'item', term: 'Item', definition: 'One thing a part holds, such as a device, a persona, an objective or a planned event. Each has a kind and an ID.', where: 'The rows under each part.' },
  { id: 'kind', term: 'Kind', definition: 'What sort of thing an item is, such as fact, persona or planned event. Also what sort of event a record is for.', where: 'The label beside each item, and the label above an event’s name.' },
  { id: 'lessons', term: 'Lessons', definition: 'The part that holds what was learned: assessments of the objectives and lessons for next time.', where: 'An event’s parts.' },
  { id: 'live', term: 'Live', definition: 'The page has a connection and shows new entries or activity when they arrive.', where: 'The status beside an event’s kind, and the Subscribers page.' },
  { id: 'member', term: 'Member', definition: 'A person who can read an event, and the rung that person reads it at.', where: 'Members on an event, for Designers.' },
  { id: 'part', term: 'Part', definition: 'One of the five sections of a record: World, Intent, As Built, As Run and Lessons.', where: 'The tiles and sections on an event.' },
  { id: 'participant', term: 'Participant', definition: 'The lowest audience: the people who take part in the event. They see only the items for participants.', where: 'View as and Members.' },
  { id: 'planned-event', term: 'Planned event', definition: 'Something the plan says will happen, such as an inject for people or a cyber event. Together, the planned events are the master scenario events list.', where: 'Intent items.' },
  { id: 'proposed', term: 'Proposed', definition: 'Suggested by an agent or an app, and not yet decided by a person.', where: 'A tag on an item.' },
  { id: 'publish', term: 'Publish', definition: 'To send an entry to a Chronicle.', where: 'The home page, and agent cards on Subscribers.' },
  { id: 'retract', term: 'Retract', definition: 'To withdraw an item. It leaves its part and stays in the history.', where: 'Latest Entries on an event.' },
  { id: 'revise', term: 'Revise', definition: 'To replace an item with a new version of it.', where: 'Latest Entries on an event.' },
  { id: 'role', term: 'Role', definition: 'What a user can do across Chronicle: Administrator, Content Developer, Range Operator or Integration.', where: 'The profile menu and the Users page.' },
  { id: 'rung', term: 'Rung', definition: 'The highest audience that a member can read an event as.', where: 'Members on an event.' },
  { id: 'scenario', term: 'Scenario', definition: 'The plan for an event. Its record holds the plan. Each execution of the scenario has its own record.', where: 'The Events list.' },
  { id: 'scenario-type', term: 'Scenario type', definition: 'The Mission Control scenario type used to design the event.', where: 'The Events list and an event’s header.' },
  { id: 'schema', term: 'Schema', definition: 'The version of the Chronicle format that the record uses.', where: 'An event’s header.' },
  { id: 'subscriber', term: 'Subscriber', definition: 'An app or agent that reads an event through its own view.', where: 'The Subscribers page.' },
  { id: 'subscription', term: 'Subscription', definition: 'What a subscriber asked to read: an audience, and the parts and kinds of item.', where: 'Each card on the Subscribers page.' },
  { id: 'world', term: 'World', definition: 'The part that holds what the world looks like: organizations, networks, devices, personas and facts.', where: 'An event’s parts.' }
];
